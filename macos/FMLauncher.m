#import "FMLauncher.h"
#import <CommonCrypto/CommonDigest.h>
#import "FMPermissions.h"
#include <libproc.h>
#include <sys/sysctl.h>

static NSString *const MacroRepo = @"https://github.com/Fuzzy-Team/Fuzzy-Macro";
static NSString *const MacroAPI = @"https://api.github.com/repos/Fuzzy-Team/Fuzzy-Macro";
static NSString *const ReleasesAPI = @"https://api.github.com/repos/Fuzzy-Team/Fuzzy-Macro/releases?per_page=100";
static NSString *const WarningsURL = @"https://raw.githubusercontent.com/Fuzzy-Team/Fuzzy-Macro-Launcher/main/compat.json";
static NSString *const ManifestURL = @"https://raw.githubusercontent.com/Fuzzy-Team/Fuzzy-Macro-Launcher/main/runtimes.json";
// The launcher's own releases are read from github.com, which has no hourly limit like the API does.
static NSString *const LauncherLatestPage = @"https://github.com/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/latest";
static NSString *const LauncherDownloadURL = @"https://github.com/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/download";
static NSString *const LauncherReleaseAPI = @"https://api.github.com/repos/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/tags/";

NSError *FMError(NSString *message) {
    return [NSError errorWithDomain:@"FuzzyMacroLauncher" code:1 userInfo:@{NSLocalizedDescriptionKey: message}];
}

const NSInteger FMBrokenEnvironment = 2;

#pragma mark - Versions

// Versions look like 1.4.1 or 1.4.1b. A letter marks a beta of that version, so 1.4.1b < 1.4.1,
// the same order the macro's own updater uses.
static BOOL FMParseVersion(NSString *v, NSInteger parts[3], NSString **letter) {
    static NSRegularExpression *re;
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        re = [NSRegularExpression regularExpressionWithPattern:@"^(\\d+)\\.(\\d+)\\.(\\d+)([A-Za-z]?)$" options:0 error:nil];
    });
    NSTextCheckingResult *m = v ? [re firstMatchInString:v options:0 range:NSMakeRange(0, v.length)] : nil;
    if (!m) return NO;
    for (int i = 0; i < 3; i++) parts[i] = [[v substringWithRange:[m rangeAtIndex:i + 1]] integerValue];
    *letter = [v substringWithRange:[m rangeAtIndex:4]];
    return YES;
}

NSComparisonResult FMCompareVersions(NSString *a, NSString *b) {
    NSInteger pa[3], pb[3];
    NSString *la, *lb;
    if (!FMParseVersion(a, pa, &la) || !FMParseVersion(b, pb, &lb)) return [a compare:b];
    for (int i = 0; i < 3; i++) {
        if (pa[i] != pb[i]) return pa[i] < pb[i] ? NSOrderedAscending : NSOrderedDescending;
    }
    if ([la isEqualToString:lb]) return NSOrderedSame;
    if (!la.length) return NSOrderedDescending;
    if (!lb.length) return NSOrderedAscending;
    return [la compare:lb];
}

#pragma mark - Network

static NSMutableURLRequest *FMRequest(NSURL *url) {
    NSMutableURLRequest *request = [NSMutableURLRequest requestWithURL:url cachePolicy:NSURLRequestReloadIgnoringLocalCacheData
                                                       timeoutInterval:30];
    [request setValue:@"Fuzzy-Macro-Launcher" forHTTPHeaderField:@"User-Agent"];
    return request;
}

// What a refused request says. GitHub answers 403 or 429 once an internet connection has used up its requests.
static NSError *FMStatusError(NSURLResponse *response, NSString *format) {
    NSHTTPURLResponse *http = (NSHTTPURLResponse *)response;
    NSInteger status = http.statusCode;
    NSDictionary *headers = http.allHeaderFields;
    if (status == 429 || (status == 403 && ([headers[@"X-RateLimit-Remaining"] isEqual:@"0"] || headers[@"Retry-After"]))) {
        return FMError(@"GitHub is limiting requests from your internet connection. Wait up to an hour, then try again. A VPN or shared network can cause this.");
    }
    return FMError([NSString stringWithFormat:format, (long)status]);
}

static NSData *FMGet(NSString *url, NSError **error) {
    __block NSData *result = nil;
    __block NSError *failure = nil;
    dispatch_semaphore_t done = dispatch_semaphore_create(0);
    [[[NSURLSession sharedSession] dataTaskWithRequest:FMRequest([NSURL URLWithString:url])
                                     completionHandler:^(NSData *data, NSURLResponse *response, NSError *e) {
        NSInteger status = [(NSHTTPURLResponse *)response statusCode];
        if (e) failure = e;
        else if (status != 200) failure = FMStatusError(response, @"The server answered with error %ld.");
        else result = data;
        dispatch_semaphore_signal(done);
    }] resume];
    dispatch_semaphore_wait(done, DISPATCH_TIME_FOREVER);
    if (failure && error) *error = failure;
    return result;
}

// Where a page ends up after its redirects. releases/latest ends at the newest release's page.
static NSURL *FMFinalURL(NSString *url, NSError **error) {
    __block NSURL *result = nil;
    __block NSError *failure = nil;
    dispatch_semaphore_t done = dispatch_semaphore_create(0);
    NSMutableURLRequest *request = FMRequest([NSURL URLWithString:url]);
    request.HTTPMethod = @"HEAD";
    [[[NSURLSession sharedSession] dataTaskWithRequest:request completionHandler:^(NSData *data, NSURLResponse *response, NSError *e) {
        NSInteger status = [(NSHTTPURLResponse *)response statusCode];
        if (e) failure = e;
        else if (status != 200) failure = FMStatusError(response, @"The server answered with error %ld.");
        else result = response.URL;
        dispatch_semaphore_signal(done);
    }] resume];
    dispatch_semaphore_wait(done, DISPATCH_TIME_FOREVER);
    if (failure && error) *error = failure;
    return result;
}

// GitHub's API answers an anonymous caller 60 times an hour. The last answer is kept with its ETag, which
// GitHub counts for nothing when nothing changed, and it's used when the limit or the connection stops a
// new one.
static NSData *FMGetCached(NSString *url, NSString *cachePath, NSError **error) {
    NSString *etagPath = [cachePath stringByAppendingString:@".etag"];
    NSData *cached = [NSData dataWithContentsOfFile:cachePath];
    NSString *etag = cached ? [NSString stringWithContentsOfFile:etagPath encoding:NSUTF8StringEncoding error:nil] : nil;
    NSMutableURLRequest *request = FMRequest([NSURL URLWithString:url]);
    if (etag.length) [request setValue:etag forHTTPHeaderField:@"If-None-Match"];
    __block NSData *result = nil;
    __block NSString *fresh = nil;
    __block NSError *failure = nil;
    dispatch_semaphore_t done = dispatch_semaphore_create(0);
    [[[NSURLSession sharedSession] dataTaskWithRequest:request completionHandler:^(NSData *data, NSURLResponse *response, NSError *e) {
        NSInteger status = [(NSHTTPURLResponse *)response statusCode];
        if (e) failure = e;
        else if (status == 304) result = cached;
        else if (status == 200) {
            result = data;
            fresh = ((NSHTTPURLResponse *)response).allHeaderFields[@"ETag"];
        } else failure = FMStatusError(response, @"The server answered with error %ld.");
        dispatch_semaphore_signal(done);
    }] resume];
    dispatch_semaphore_wait(done, DISPATCH_TIME_FOREVER);
    if (result && fresh) {
        [result writeToFile:cachePath atomically:YES];
        [fresh writeToFile:etagPath atomically:YES encoding:NSUTF8StringEncoding error:nil];
    }
    if (!result && cached) return cached;
    if (!result && error) *error = failure;
    return result;
}

@interface FMDownload : NSObject <NSURLSessionDownloadDelegate>
@property (copy) NSString *destination;
@property (copy) NSString *message;
@property (copy) FMProgress progress;
@property (strong) NSError *error;
@property (strong) dispatch_semaphore_t done;
@end

@implementation FMDownload
- (void)URLSession:(NSURLSession *)session downloadTask:(NSURLSessionDownloadTask *)task didWriteData:(int64_t)written
 totalBytesWritten:(int64_t)total totalBytesExpectedToWrite:(int64_t)expected {
    self.progress(expected > 0 ? (double)total / expected : -1, self.message);
}

- (void)URLSession:(NSURLSession *)session downloadTask:(NSURLSessionDownloadTask *)task didFinishDownloadingToURL:(NSURL *)location {
    NSInteger status = [(NSHTTPURLResponse *)task.response statusCode];
    if (status != 200) {
        self.error = FMStatusError(task.response, @"The download failed with error %ld.");
        return;
    }
    NSError *error = nil;
    [[NSFileManager defaultManager] removeItemAtPath:self.destination error:nil];
    if (![[NSFileManager defaultManager] moveItemAtURL:location toURL:[NSURL fileURLWithPath:self.destination] error:&error]) {
        self.error = error;
    }
}

- (void)URLSession:(NSURLSession *)session task:(NSURLSessionTask *)task didCompleteWithError:(NSError *)error {
    if (error && !self.error) self.error = error;
    dispatch_semaphore_signal(self.done);
}
@end

static BOOL FMDownloadFile(NSString *url, NSString *destination, NSString *message, FMProgress progress, NSError **error) {
    FMDownload *download = [FMDownload new];
    download.destination = destination;
    download.message = message;
    download.progress = progress;
    download.done = dispatch_semaphore_create(0);
    progress(-1, message);
    NSURLSession *session = [NSURLSession sessionWithConfiguration:[NSURLSessionConfiguration defaultSessionConfiguration]
                                                          delegate:download delegateQueue:nil];
    [[session downloadTaskWithRequest:FMRequest([NSURL URLWithString:url])] resume];
    dispatch_semaphore_wait(download.done, DISPATCH_TIME_FOREVER);
    [session finishTasksAndInvalidate];
    if (download.error && error) *error = download.error;
    return download.error == nil;
}

#pragma mark - Files

static BOOL FMRun(NSString *tool, NSArray *arguments, NSError **error) {
    NSTask *task = [NSTask new];
    task.launchPath = tool;
    task.arguments = arguments;
    @try {
        [task launch];
    } @catch (NSException *exception) {
        if (error) *error = FMError(exception.reason);
        return NO;
    }
    [task waitUntilExit];
    if (task.terminationStatus != 0) {
        if (error) *error = FMError([NSString stringWithFormat:@"%@ failed with code %d.", tool.lastPathComponent, task.terminationStatus]);
        return NO;
    }
    return YES;
}

// The tool's output, or nil when it fails.
static NSString *FMOutput(NSString *tool, NSArray *arguments) {
    NSTask *task = [NSTask new];
    task.launchPath = tool;
    task.arguments = arguments;
    NSPipe *pipe = [NSPipe pipe];
    task.standardOutput = pipe;
    task.standardError = [NSFileHandle fileHandleWithNullDevice];
    @try {
        [task launch];
    } @catch (NSException *exception) {
        return nil;
    }
    NSData *data = [pipe.fileHandleForReading readDataToEndOfFile];
    [task waitUntilExit];
    if (task.terminationStatus != 0) return nil;
    // unzip prints some bytes of names such as Japanese ones as "?", which leaves broken UTF-8.
    return [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding]
        ?: [[NSString alloc] initWithData:data encoding:NSISOLatin1StringEncoding];
}

// Zip names the launcher will unpack: relative, no parent-directory pieces, no drive letters.
static BOOL FMZipNameSafe(NSString *name) {
    if (!name.length) return NO;
    if ([name rangeOfString:@"\0"].location != NSNotFound) return NO;
    NSString *normalized = [name stringByReplacingOccurrencesOfString:@"\\" withString:@"/"];
    if ([normalized hasPrefix:@"/"]) return NO;
    if (normalized.length >= 2 && [normalized characterAtIndex:1] == ':') return NO;
    for (NSString *part in [normalized componentsSeparatedByString:@"/"]) {
        if ([part isEqualToString:@".."]) return NO;
    }
    return YES;
}

// After unpack, a symlink whose target sits outside folder would let later reads escape.
static BOOL FMUnpackedTreeSafe(NSString *folder, NSError **error) {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *root = folder.stringByResolvingSymlinksInPath;
    NSString *prefix = [root stringByAppendingString:@"/"];
    NSDirectoryEnumerator *walk = [fm enumeratorAtPath:folder];
    for (NSString *relative in walk) {
        if (![walk.fileAttributes[NSFileType] isEqualToString:NSFileTypeSymbolicLink]) continue;
        NSString *resolved = [[folder stringByAppendingPathComponent:relative] stringByResolvingSymlinksInPath];
        if (![resolved isEqualToString:root] && ![resolved hasPrefix:prefix]) {
            if (error) *error = FMError(@"That zip holds a link the launcher won't unpack.");
            return NO;
        }
    }
    return YES;
}

// Lists the zip first so a name with ".." or an absolute path never reaches ditto, then unpacks and
// refuses links that resolve outside the destination. ditto itself never writes through a link in the zip.
static BOOL FMUnpackZip(NSString *zip, NSString *folder, NSError **error) {
    NSString *listing = FMOutput(@"/usr/bin/unzip", @[@"-Z1", zip]);
    if (!listing) {
        if (error) *error = FMError(@"That zip couldn't be read.");
        return NO;
    }
    for (NSString *line in [listing componentsSeparatedByCharactersInSet:[NSCharacterSet newlineCharacterSet]]) {
        if (!line.length) continue;
        if (!FMZipNameSafe(line)) {
            if (error) *error = FMError(@"That zip holds a path the launcher won't unpack.");
            return NO;
        }
    }
    NSFileManager *fm = [NSFileManager defaultManager];
    [fm createDirectoryAtPath:folder withIntermediateDirectories:YES attributes:nil error:nil];
    if (!FMRun(@"/usr/bin/ditto", @[@"-x", @"-k", zip, folder], error)) return NO;
    if (!FMUnpackedTreeSafe(folder, error)) {
        [fm removeItemAtPath:folder error:nil];
        return NO;
    }
    return YES;
}

static NSString *FMSHA256(NSString *path) {
    NSFileHandle *file = [NSFileHandle fileHandleForReadingAtPath:path];
    if (!file) return nil;
    CC_SHA256_CTX context;
    CC_SHA256_Init(&context);
    while (YES) {
        @autoreleasepool {
            NSData *chunk = [file readDataOfLength:1 << 20];
            if (!chunk.length) break;
            CC_SHA256_Update(&context, chunk.bytes, (CC_LONG)chunk.length);
        }
    }
    [file closeFile];
    unsigned char digest[CC_SHA256_DIGEST_LENGTH];
    CC_SHA256_Final(digest, &context);
    NSMutableString *hex = [NSMutableString string];
    for (int i = 0; i < CC_SHA256_DIGEST_LENGTH; i++) [hex appendFormat:@"%02x", digest[i]];
    return hex;
}

// Regular files and links under root, as relative paths.
static NSArray<NSString *> *FMListFiles(NSString *root) {
    NSMutableArray *files = [NSMutableArray array];
    NSDirectoryEnumerator *walk = [[NSFileManager defaultManager] enumeratorAtPath:root];
    for (NSString *relative in walk) {
        NSString *type = walk.fileAttributes[NSFileType];
        if ([type isEqualToString:NSFileTypeRegular] || [type isEqualToString:NSFileTypeSymbolicLink]) [files addObject:relative];
    }
    return files;
}

static id FMReadJSON(NSString *path) {
    NSData *data = [NSData dataWithContentsOfFile:path];
    return data ? [NSJSONSerialization JSONObjectWithData:data options:NSJSONReadingMutableContainers error:nil] : nil;
}

static void FMWriteJSON(id object, NSString *path) {
    [[NSJSONSerialization dataWithJSONObject:object options:NSJSONWritingPrettyPrinted error:nil] writeToFile:path atomically:YES];
}

// The user's own files. Installs only add them when missing; the macro copies its default
// patterns into settings/patterns itself. Versions before 1.3.3 keep timings and reports in src/data/user.
static BOOL FMIsUserData(NSString *relative) {
    return [relative hasPrefix:@"settings/profiles/"] || [relative hasPrefix:@"settings/patterns/"] || [relative hasPrefix:@"src/data/user/"];
}

#pragma mark - Instances

// The macro's own record of the commit its files came from, which its window shows after the version.
// The macro's updater writes and removes it too, so both always read the same one.
static NSString *FMCommitMarker(NSString *macro) {
    return [macro stringByAppendingPathComponent:@"src/webapp/updated_commit.txt"];
}

static NSString *FMTrimmedFile(NSString *path) {
    NSString *text = [NSString stringWithContentsOfFile:path encoding:NSUTF8StringEncoding error:nil];
    return [text stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]];
}

// A commit marker's id, or nil when the file doesn't hold one.
static NSString *FMReadCommit(NSString *marker) {
    NSString *text = FMTrimmedFile(marker);
    NSCharacterSet *other = [NSCharacterSet characterSetWithCharactersInString:@"0123456789abcdefABCDEF"].invertedSet;
    return text.length >= 7 && text.length <= 40 && [text rangeOfCharacterFromSet:other].location == NSNotFound ? text : nil;
}

static BOOL FMWriteCommit(NSString *sha, NSString *marker, NSError **error) {
    return [[sha substringToIndex:MIN(7, sha.length)] writeToFile:marker atomically:YES encoding:NSUTF8StringEncoding error:error];
}

// Earlier launchers kept the commit in their own commit.txt, as "version id". It moves into the marker,
// unless the macro has changed version since or has written the marker more recently.
static void FMMoveCommitNote(NSString *folder, NSString *macro, NSString *marker) {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *note = [folder stringByAppendingPathComponent:@"commit.txt"];
    NSArray *parts = [FMTrimmedFile(note) componentsSeparatedByString:@" "];
    NSString *version = FMTrimmedFile([macro stringByAppendingPathComponent:@"src/webapp/version.txt"]);
    // Without the macro's files there's nothing to compare against yet.
    if (!parts || !version) return;
    NSDate *noted = [fm attributesOfItemAtPath:note error:nil].fileModificationDate;
    NSDate *marked = [fm attributesOfItemAtPath:marker error:nil].fileModificationDate;
    if (parts.count == 2 && [parts[0] isEqualToString:version] && (!marked || [marked compare:noted] == NSOrderedAscending)
        && !FMWriteCommit(parts[1], marker, nil)) return;
    [fm removeItemAtPath:note error:nil];
}

@implementation FMInstance {
    NSString *_root;
}

- (instancetype)initWithRoot:(NSString *)root folder:(NSString *)folder {
    if ((self = [super init])) {
        _root = root;
        _folder = [folder copy];
        NSDictionary *info = FMReadJSON([self.path stringByAppendingPathComponent:@"instance.json"]);
        _name = [info[@"name"] isKindOfClass:[NSString class]] ? info[@"name"] : folder;
        _externalPath = [info[@"macro"] isKindOfClass:[NSString class]] ? info[@"macro"] : nil;
        _beta = [info[@"beta"] isEqual:@YES];
        NSDictionary *schedule = [info[@"schedule"] isKindOfClass:[NSDictionary class]] ? info[@"schedule"] : nil;
        if ([schedule[@"start"] isKindOfClass:[NSString class]] && [schedule[@"stop"] isKindOfClass:[NSString class]]) {
            _scheduleStart = schedule[@"start"];
            _scheduleStop = schedule[@"stop"];
            _scheduleUpdate = [schedule[@"update"] isEqual:@YES];
        }
    }
    return self;
}

- (NSString *)path { return [_root stringByAppendingPathComponent:self.folder]; }
- (NSString *)macroPath { return self.externalPath ?: [self.path stringByAppendingPathComponent:@"macro"]; }
- (NSString *)logPath { return [self.path stringByAppendingPathComponent:@"latest.log"]; }

- (NSString *)version {
    NSString *file = [self.macroPath stringByAppendingPathComponent:@"src/webapp/version.txt"];
    NSString *text = [NSString stringWithContentsOfFile:file encoding:NSUTF8StringEncoding error:nil];
    text = [text stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]];
    return text.length ? text : nil;
}

- (NSString *)commit {
    FMMoveCommitNote(self.path, self.macroPath, FMCommitMarker(self.macroPath));
    return FMReadCommit(FMCommitMarker(self.macroPath));
}

- (void)save {
    NSMutableDictionary *info = [@{@"name": self.name} mutableCopy];
    if (self.externalPath) info[@"macro"] = self.externalPath;
    if (self.beta) info[@"beta"] = @YES;
    if (self.scheduleStart && self.scheduleStop) {
        NSMutableDictionary *schedule = [@{@"start": self.scheduleStart, @"stop": self.scheduleStop} mutableCopy];
        if (self.scheduleUpdate) schedule[@"update"] = @YES;
        info[@"schedule"] = schedule;
    }
    FMWriteJSON(info, [self.path stringByAppendingPathComponent:@"instance.json"]);
}

// The last 50 runs are kept. A run is written when it starts and finished when it ends.
- (NSString *)historyPath { return [self.path stringByAppendingPathComponent:@"history.json"]; }

- (NSArray<NSDictionary *> *)runs {
    id list = FMReadJSON([self historyPath]);
    return [list isKindOfClass:[NSArray class]] ? list : @[];
}

- (void)beginRun:(NSString *)reason agentBirth:(unsigned long long)birth {
    NSMutableArray *runs = [[self runs] mutableCopy];
    NSDictionary *last = runs.lastObject;
    if (birth && !last[@"end"] && [last[@"agentBirth"] isEqual:@(birth)]) return;
    NSNumber *start = birth ? @(birth / 1000000ULL) : @((long long)[NSDate date].timeIntervalSince1970);
    NSMutableDictionary *run = [@{@"start": start, @"version": self.version ?: @"", @"reason": reason ?: @"you"} mutableCopy];
    if (birth) run[@"agentBirth"] = @(birth);
    [runs addObject:run];
    if (runs.count > 50) [runs removeObjectsInRange:NSMakeRange(0, runs.count - 50)];
    FMWriteJSON(runs, [self historyPath]);
}

- (void)endRun:(NSString *)result {
    NSMutableArray *runs = [[self runs] mutableCopy];
    NSMutableDictionary *last = [runs.lastObject mutableCopy];
    if (!last || last[@"end"]) return;
    last[@"end"] = @((long long)[[NSDate date] timeIntervalSince1970]);
    last[@"result"] = result;
    runs[runs.count - 1] = last;
    FMWriteJSON(runs, [self historyPath]);
}
@end

@implementation FMCommit
@end

@implementation FMRelease
@end

@implementation FMLauncherUpdate
@end

#pragma mark - Launcher

@implementation FMLauncher {
    FMKeepAlive *_keepAlive;
}

- (instancetype)init {
    if ((self = [super init])) {
        NSString *support = NSSearchPathForDirectoriesInDomains(NSApplicationSupportDirectory, NSUserDomainMask, YES).firstObject;
        _root = [support stringByAppendingPathComponent:@"Fuzzy Macro Launcher"];
        for (NSString *folder in @[@"instances", @"addons", @"downloads"]) {
            [[NSFileManager defaultManager] createDirectoryAtPath:[_root stringByAppendingPathComponent:folder]
                                      withIntermediateDirectories:YES attributes:nil error:nil];
        }
        [self detectPlatform];
    }
    return self;
}

// Matches the Macs install_dependencies.command supports. Apple Silicon is checked directly so a
// copy running under Rosetta still gets the Apple Silicon runtime.
- (void)detectPlatform {
    NSOperatingSystemVersion os = [NSProcessInfo processInfo].operatingSystemVersion;
    int arm64 = 0;
    size_t size = sizeof(arm64);
    sysctlbyname("hw.optional.arm64", &arm64, &size, NULL, 0);
    if (arm64) {
        if (os.majorVersion >= 13) _platform = @"macos-arm64";
        else _unsupportedReason = @"Fuzzy Macro needs macOS Ventura (13) or later on Apple Silicon Macs.";
    } else if (os.majorVersion >= 12) {
        _platform = @"macos-x86_64";
    } else if (os.majorVersion >= 11 || os.minorVersion >= 15) {
        _platform = @"macos-x86_64-10.15";
    } else {
        _platform = @"macos-x86_64-10.12";
    }
}

- (NSString *)instancesPath { return [self.root stringByAppendingPathComponent:@"instances"]; }
- (NSString *)environmentPath { return [NSHomeDirectory() stringByAppendingPathComponent:@"fuzzy-macro-env"]; }

- (NSArray<FMInstance *> *)instances {
    NSMutableArray *instances = [NSMutableArray array];
    for (NSString *folder in [[NSFileManager defaultManager] contentsOfDirectoryAtPath:self.instancesPath error:nil]) {
        BOOL directory = NO;
        NSString *path = [self.instancesPath stringByAppendingPathComponent:folder];
        if (![folder hasPrefix:@"."] && [[NSFileManager defaultManager] fileExistsAtPath:path isDirectory:&directory] && directory) {
            [instances addObject:[[FMInstance alloc] initWithRoot:self.instancesPath folder:folder]];
        }
    }
    [instances sortUsingComparator:^NSComparisonResult(FMInstance *a, FMInstance *b) {
        return [a.name localizedStandardCompare:b.name];
    }];
    return instances;
}

- (FMInstance *)createInstanceNamed:(NSString *)name error:(NSError **)error {
    return [self instanceNamed:name externalPath:nil error:error];
}

// A new instance folder. With externalPath it only holds the launcher's notes (name, log); the
// macro stays where the user keeps it.
- (FMInstance *)instanceNamed:(NSString *)name externalPath:(NSString *)externalPath error:(NSError **)error {
    NSString *base = [[[name componentsSeparatedByCharactersInSet:[NSCharacterSet characterSetWithCharactersInString:@"/:"]]
                       componentsJoinedByString:@"-"] stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceCharacterSet]];
    while ([base hasPrefix:@"."]) base = [base substringFromIndex:1];
    if (!base.length) base = @"Fuzzy Macro";
    NSString *folder = base;
    for (int n = 2; [[NSFileManager defaultManager] fileExistsAtPath:[self.instancesPath stringByAppendingPathComponent:folder]]; n++) {
        folder = [NSString stringWithFormat:@"%@ %d", base, n];
    }
    FMInstance *instance = [[FMInstance alloc] initWithRoot:self.instancesPath folder:folder];
    instance.name = name;
    instance.externalPath = externalPath;
    if (![[NSFileManager defaultManager] createDirectoryAtPath:externalPath ? instance.path : instance.macroPath
                                   withIntermediateDirectories:YES attributes:nil error:error]) {
        return nil;
    }
    [instance save];
    return instance;
}

#pragma mark Existing installations

// A Fuzzy Macro folder has the files the launcher runs and reads the version from.
static BOOL FMIsMacro(NSString *path) {
    NSFileManager *fm = [NSFileManager defaultManager];
    return [fm fileExistsAtPath:[path stringByAppendingPathComponent:@"src/webapp/version.txt"]]
        && [fm fileExistsAtPath:[path stringByAppendingPathComponent:@"src/main.py"]];
}

// Existance Macro, which Fuzzy Macro came from, starts with e_macro.command and keeps its data in settings.
static BOOL FMIsExistance(NSString *path) {
    NSFileManager *fm = [NSFileManager defaultManager];
    BOOL directory = NO;
    return [fm fileExistsAtPath:[path stringByAppendingPathComponent:@"e_macro.command"]]
        && [fm fileExistsAtPath:[path stringByAppendingPathComponent:@"settings"] isDirectory:&directory] && directory;
}

// Copies source over target, following links so the copy doesn't depend on the original. A missing
// source is skipped, and so is a link back to a folder that's being copied.
static BOOL FMCopyContents(NSString *source, NSString *target, NSMutableSet *parents, NSError **error) {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *real = source.stringByResolvingSymlinksInPath;
    BOOL directory = NO;
    if (![fm fileExistsAtPath:real isDirectory:&directory] || [parents containsObject:real]) return YES;
    if (!directory) {
        [fm removeItemAtPath:target error:nil];
        return [fm createDirectoryAtPath:target.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:error]
            && [fm copyItemAtPath:real toPath:target error:error];
    }
    if (![fm createDirectoryAtPath:target withIntermediateDirectories:YES attributes:nil error:error]) return NO;
    NSArray *names = [fm contentsOfDirectoryAtPath:real error:error];
    if (!names) return NO;
    [parents addObject:real];
    for (NSString *name in names) {
        if (!FMCopyContents([real stringByAppendingPathComponent:name], [target stringByAppendingPathComponent:name], parents, error)) return NO;
    }
    [parents removeObject:real];
    return YES;
}

// Looks for Fuzzy Macro and Existance Macro folders under root, depth folders down. A match isn't searched further.
static void FMSearch(NSString *root, int depth, NSMutableArray *found, NSMutableArray *existance) {
    NSFileManager *fm = [NSFileManager defaultManager];
    // Downloads of it are named after the repository, like bss-macro-py-main.
    if ([root.lastPathComponent.lowercaseString hasPrefix:@"bss-macro-py"] && FMIsExistance(root)) return [existance addObject:root];
    if (FMIsMacro(root)) return [found addObject:root];
    if (depth == 0) return;
    for (NSString *name in [fm contentsOfDirectoryAtPath:root error:nil]) {
        if ([name hasPrefix:@"."] || [name isEqualToString:@"Library"] || [name.pathExtension isEqualToString:@"app"]) continue;
        NSString *path = [root stringByAppendingPathComponent:name];
        // Links are skipped so a loop can't trap the search.
        NSDictionary *attributes = [fm attributesOfItemAtPath:path error:nil];
        if ([attributes[NSFileType] isEqualToString:NSFileTypeDirectory]) FMSearch(path, depth - 1, found, existance);
    }
}

- (NSArray<NSString *> *)findInstallationsWithProgress:(FMProgress)progress existance:(NSMutableArray<NSString *> *)existance {
    NSString *home = NSHomeDirectory();
    NSMutableArray *found = [NSMutableArray array], *old = [NSMutableArray array];
    // Downloads, the Desktop and Documents hold the unzipped folder, sometimes inside another folder.
    NSArray *places = @[@[@"Desktop", @3], @[@"Documents", @3], @[@"Downloads", @3], @[@"your home folder", @1], @[@"Applications", @1]];
    for (NSUInteger i = 0; i < places.count; i++) {
        NSString *name = places[i][0];
        if (progress) progress((double)i / places.count, [@"Looking in " stringByAppendingString:name]);
        NSString *root = i < 3 ? [home stringByAppendingPathComponent:name] : i == 3 ? home : @"/Applications";
        FMSearch(root, [places[i][1] intValue], found, old);
    }
    if (progress) progress(1, @"");

    NSArray *handled = [self settings][@"existance"] ?: @[];
    for (NSString *path in old) {
        NSString *real = path.stringByResolvingSymlinksInPath;
        if (![handled containsObject:real] && ![existance containsObject:real]) [existance addObject:real];
    }

    NSMutableSet *known = [NSMutableSet setWithArray:[self settings][@"seen"] ?: @[]];
    for (FMInstance *instance in [self instances]) {
        if (instance.externalPath) [known addObject:instance.externalPath];
    }
    NSMutableArray *result = [NSMutableArray array];
    for (NSString *path in found) {
        NSString *real = path.stringByResolvingSymlinksInPath;
        if (![known containsObject:real] && ![result containsObject:real]) [result addObject:real];
    }
    return result;
}

- (NSArray<FMInstance *> *)adoptInstallations:(NSArray<NSString *> *)paths {
    NSMutableDictionary *settings = [self settings];
    NSMutableArray *seen = [settings[@"seen"] mutableCopy] ?: [NSMutableArray array];
    NSMutableArray *adopted = [NSMutableArray array];
    for (NSString *path in paths) {
        FMInstance *instance = [self instanceNamed:path.lastPathComponent externalPath:path error:nil];
        if (!instance) continue;
        [adopted addObject:instance];
        [seen addObject:path];
    }
    settings[@"seen"] = seen;
    [self saveSettings:settings];
    return adopted;
}

- (FMInstance *)addInstallationAt:(NSString *)path error:(NSError **)error {
    NSString *real = path.stringByResolvingSymlinksInPath;
    if (!FMIsMacro(real)) {
        if (error) *error = FMError(@"That folder doesn't have Fuzzy Macro in it. Pick the folder that holds run_macro.command.");
        return nil;
    }
    for (FMInstance *instance in [self instances]) {
        if ([instance.externalPath isEqualToString:real]) return instance;
    }
    FMInstance *instance = [self instanceNamed:real.lastPathComponent externalPath:real error:error];
    // Removing it later must not bring it back through the automatic search.
    if (instance) {
        NSMutableDictionary *settings = [self settings];
        NSArray *seen = settings[@"seen"] ?: @[];
        settings[@"seen"] = [seen arrayByAddingObject:real];
        [self saveSettings:settings];
    }
    return instance;
}

#pragma mark Existance Macro

- (BOOL)isExistanceMacro:(NSString *)path {
    return FMIsExistance(path);
}

// What the original migration script keeps. The models go in after the install, which would
// otherwise replace one that has the same name as a model in the release.
- (BOOL)copyExistanceData:(NSString *)path into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error {
    return [self copyExistance:path items:@[@"settings/profiles", @"settings/patterns", @"settings/generalsettings.txt", @"src/data/user"]
                          into:instance progress:progress error:error];
}

- (BOOL)copyExistanceModels:(NSString *)path into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error {
    return [self copyExistance:path items:@[@"src/data/models"] into:instance progress:progress error:error];
}

- (BOOL)copyExistance:(NSString *)path items:(NSArray<NSString *> *)items into:(FMInstance *)instance
             progress:(FMProgress)progress error:(NSError **)error {
    // It may have been moved since the search found it.
    if (!FMIsExistance(path)) {
        if (error) *error = FMError([NSString stringWithFormat:@"Existance Macro isn't in %@ anymore.", path.stringByAbbreviatingWithTildeInPath]);
        return NO;
    }
    progress(-1, @"Copying your Existance Macro data");
    for (NSString *relative in items) {
        if (!FMCopyContents([path stringByAppendingPathComponent:relative], [instance.macroPath stringByAppendingPathComponent:relative],
                            [NSMutableSet set], error)) return NO;
    }
    return YES;
}

- (void)ignoreExistance:(NSString *)path {
    NSMutableDictionary *settings = [self settings];
    NSArray *handled = settings[@"existance"] ?: @[];
    settings[@"existance"] = [handled arrayByAddingObject:path.stringByResolvingSymlinksInPath];
    [self saveSettings:settings];
}

- (BOOL)renameInstance:(FMInstance *)instance to:(NSString *)name error:(NSError **)error {
    instance.name = name;
    [instance save];
    return YES;
}

- (BOOL)trashInstance:(FMInstance *)instance error:(NSError **)error {
    // An instance for a copy the user already had keeps its folder, so its job would go on starting it.
    if ([self.keepAlive isOnForFolder:instance.folder] && ![self.keepAlive turnOffForFolder:instance.folder error:error]) return NO;
    return [[NSFileManager defaultManager] trashItemAtURL:[NSURL fileURLWithPath:instance.path] resultingItemURL:nil error:error];
}

- (FMKeepAlive *)keepAlive {
    if (!_keepAlive) _keepAlive = [[FMKeepAlive alloc] initWithHome:NSHomeDirectory() launchctl:@"/bin/launchctl"];
    return _keepAlive;
}

- (NSMutableDictionary *)settings {
    NSMutableDictionary *settings = FMReadJSON([self.root stringByAppendingPathComponent:@"launcher.json"]);
    return [settings isKindOfClass:[NSMutableDictionary class]] ? settings : [NSMutableDictionary dictionary];
}

- (void)saveSettings:(NSDictionary *)settings {
    FMWriteJSON(settings, [self.root stringByAppendingPathComponent:@"launcher.json"]);
}

- (BOOL)boolSetting:(NSString *)key fallback:(BOOL)fallback {
    id value = [self settings][key];
    return [value isKindOfClass:[NSNumber class]] ? [value boolValue] : fallback;
}

- (void)setBoolSetting:(NSString *)key to:(BOOL)on {
    NSMutableDictionary *settings = [self settings];
    settings[key] = @(on);
    [self saveSettings:settings];
}

- (BOOL)macroWindowOpen:(pid_t)pid {
    NSString *sockets = FMOutput(@"/usr/sbin/lsof", @[@"-nP", @"-a", @"-iTCP", @"-p", [NSString stringWithFormat:@"%d", pid]]);
    if (!sockets) return NO;
    static NSRegularExpression *socket;
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        socket = [NSRegularExpression regularExpressionWithPattern:@"TCP (?:127\\.0\\.0\\.1|\\[::1\\]|localhost):(\\d+)(->\\S+)? \\((LISTEN|ESTABLISHED)\\)"
                                                           options:0 error:nil];
    });
    NSMutableSet *servers = [NSMutableSet set], *clients = [NSMutableSet set];
    [socket enumerateMatchesInString:sockets options:0 range:NSMakeRange(0, sockets.length)
                          usingBlock:^(NSTextCheckingResult *match, NSMatchingFlags flags, BOOL *stop) {
        BOOL listening = [[sockets substringWithRange:[match rangeAtIndex:3]] isEqualToString:@"LISTEN"];
        [(listening ? servers : clients) addObject:[sockets substringWithRange:[match rangeAtIndex:1]]];
    }];
    return [servers intersectsSet:clients];
}

- (NSDictionary *)usageOfProcess:(pid_t)pid {
    NSString *table = FMOutput(@"/bin/ps", @[@"-A", @"-o", @"pid=,ppid=,%cpu=,rss="]);
    if (!table) return nil;
    NSMutableDictionary<NSNumber *, NSMutableArray *> *children = [NSMutableDictionary dictionary];
    NSMutableDictionary<NSNumber *, NSArray *> *rows = [NSMutableDictionary dictionary];
    for (NSString *line in [table componentsSeparatedByString:@"\n"]) {
        NSArray *fields = [[line stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceCharacterSet]]
                           componentsSeparatedByCharactersInSet:[NSCharacterSet whitespaceCharacterSet]];
        fields = [fields filteredArrayUsingPredicate:[NSPredicate predicateWithFormat:@"length > 0"]];
        if (fields.count != 4) continue;
        NSNumber *process = @([fields[0] intValue]), *parent = @([fields[1] intValue]);
        // Some languages write the CPU with a decimal comma.
        double cpu = [[fields[2] stringByReplacingOccurrencesOfString:@"," withString:@"."] doubleValue];
        rows[process] = @[@(cpu), @([fields[3] longLongValue])];
        if (!children[parent]) children[parent] = [NSMutableArray array];
        [children[parent] addObject:process];
    }
    if (!rows[@(pid)]) return nil;
    // The macro runs parts of itself in child processes, so they count too.
    double cpu = 0;
    long long kilobytes = 0;
    NSMutableArray *queue = [NSMutableArray arrayWithObject:@(pid)];
    NSMutableSet *seen = [NSMutableSet set];
    while (queue.count) {
        NSNumber *process = queue.lastObject;
        [queue removeLastObject];
        if ([seen containsObject:process]) continue;
        [seen addObject:process];
        cpu += [rows[process][0] doubleValue];
        kilobytes += [rows[process][1] longLongValue];
        [queue addObjectsFromArray:children[process] ?: @[]];
    }
    return @{@"cpu": @(cpu), @"memory": @(kilobytes * 1024)};
}

#pragma mark Open at login

// A launch agent opens the launcher at login. It names the app's path, so it's written again each time the
// launcher opens in case the app moved.
static NSString *const FMLoginLabel = @"com.fuzzyteam.fuzzymacrolauncher";

static NSString *FMLoginAgentPath(void) {
    return [NSHomeDirectory() stringByAppendingPathComponent:[NSString stringWithFormat:@"Library/LaunchAgents/%@.plist", FMLoginLabel]];
}

- (BOOL)opensAtLogin {
    return [[NSFileManager defaultManager] fileExistsAtPath:FMLoginAgentPath()];
}

- (void)setOpensAtLogin:(BOOL)on {
    NSString *path = FMLoginAgentPath();
    if (!on) {
        [[NSFileManager defaultManager] removeItemAtPath:path error:nil];
        return;
    }
    [[NSFileManager defaultManager] createDirectoryAtPath:path.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:nil];
    NSDictionary *agent = @{@"Label": FMLoginLabel, @"ProgramArguments": @[@"/usr/bin/open", @"-g", [NSBundle mainBundle].bundlePath, @"--args", @"--login"],
                            @"RunAtLoad": @YES, @"LimitLoadToSessionType": @"Aqua"};
    [agent writeToFile:path atomically:YES];
}

#pragma mark Debug export

// The name of the profile the macro uses now.
static NSString *FMCurrentProfile(FMInstance *instance) {
    NSString *current = [[NSString stringWithContentsOfFile:[instance.macroPath stringByAppendingPathComponent:@"src/data/user/current_profile.txt"]
                                                   encoding:NSUTF8StringEncoding error:nil]
                         stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]];
    return current.length && ![current containsString:@"/"] && ![current containsString:@".."] ? current : @"default";
}

// The webhook, bot token and private server links a profile can hold. The macro's own profile export
// empties the same ones.
static BOOL FMIsSensitiveSetting(NSString *key, NSString *value) {
    return [@[@"discord_bot_token", @"webhook_link", @"field_alt_webhook", @"pattern_sync_webhook"] containsObject:key]
        || ([key hasPrefix:@"tad_alt_"] && [key hasSuffix:@"_webhook"])
        || [key containsString:@"private_server_link"]
        || ([key hasPrefix:@"route_"] && [value hasPrefix:@"https://"]);
}

// A settings file with its sensitive values emptied. Lines are key=value.
static NSString *FMScrubSettings(NSString *text) {
    NSMutableArray *lines = [NSMutableArray array];
    for (NSString *line in [text componentsSeparatedByString:@"\n"]) {
        NSRange equals = [line rangeOfString:@"="];
        NSString *key = equals.location == NSNotFound ? nil : [line substringToIndex:equals.location];
        BOOL sensitive = key && FMIsSensitiveSetting(key, [line substringFromIndex:NSMaxRange(equals)]);
        [lines addObject:sensitive ? [key stringByAppendingString:@"="] : line];
    }
    return [lines componentsJoinedByString:@"\n"];
}

- (BOOL)exportDebugFor:(FMInstance *)instance to:(NSString *)zipPath usage:(NSString *)usage error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *folder = [NSTemporaryDirectory() stringByAppendingPathComponent:[NSUUID UUID].UUIDString];
    if (![fm createDirectoryAtPath:folder withIntermediateDirectories:YES attributes:nil error:error]) return NO;

    // The profile as saved, so a profile the macro can't load is still in it.
    NSString *name = FMCurrentProfile(instance);
    NSString *profile = [instance.macroPath stringByAppendingPathComponent:[@"settings/profiles" stringByAppendingPathComponent:name]];
    if ([fm fileExistsAtPath:profile]) {
        NSString *target = [folder stringByAppendingPathComponent:[@"profile" stringByAppendingPathComponent:name]];
        [fm createDirectoryAtPath:target withIntermediateDirectories:YES attributes:nil error:nil];
        for (NSString *file in @[@"settings.txt", @"generalsettings.txt", @"fields.txt"]) {
            NSString *text = [NSString stringWithContentsOfFile:[profile stringByAppendingPathComponent:file] encoding:NSUTF8StringEncoding error:nil];
            if (!text) continue;
            if (![file isEqualToString:@"fields.txt"]) text = FMScrubSettings(text);
            [text writeToFile:[target stringByAppendingPathComponent:file] atomically:NO encoding:NSUTF8StringEncoding error:nil];
        }
    } else {
        [[NSString stringWithFormat:@"Profile '%@' not found", name] writeToFile:[folder stringByAppendingPathComponent:@"profile_export_error.txt"]
                                                                       atomically:NO encoding:NSUTF8StringEncoding error:nil];
    }

    if ([fm fileExistsAtPath:instance.logPath]) [fm copyItemAtPath:instance.logPath toPath:[folder stringByAppendingPathComponent:@"latest.log"] error:nil];

    NSString *python = [self.environmentPath stringByAppendingPathComponent:@"bin/python"];
    NSString *pythonVersion = [[FMOutput(python, @[@"--version"]) stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]]
                               stringByReplacingOccurrencesOfString:@"Python " withString:@""];
    NSString *info = [NSString stringWithFormat:@"platform=macOS %@\nmachine=%@\nchip=%@\ncpu_cores=%lu\nmemory_gb=%.1f\n"
                      "python_version=%@\nmacro_version=%@\nlauncher_version=%@\ninstance=%@\n",
                      [NSProcessInfo processInfo].operatingSystemVersionString,
                      [self.platform containsString:@"arm64"] ? @"arm64" : @"x86_64",
                      [self.platform containsString:@"arm64"] ? @"Apple Silicon" : @"Intel",
                      (unsigned long)[NSProcessInfo processInfo].activeProcessorCount, [NSProcessInfo processInfo].physicalMemory / 1e9,
                      pythonVersion.length ? pythonVersion : @"missing", instance.version ?: @"files missing",
                      [NSBundle mainBundle].infoDictionary[@"CFBundleShortVersionString"] ?: @"unknown", instance.name];
    [info writeToFile:[folder stringByAppendingPathComponent:@"system_info.txt"] atomically:NO encoding:NSUTF8StringEncoding error:nil];
    if (usage.length) [usage writeToFile:[folder stringByAppendingPathComponent:@"usage.csv"] atomically:NO encoding:NSUTF8StringEncoding error:nil];

    [fm removeItemAtPath:zipPath error:nil];
    BOOL ok = FMRun(@"/usr/bin/ditto", @[@"-c", @"-k", folder, zipPath], error);
    [fm removeItemAtPath:folder error:nil];
    return ok;
}

#pragma mark Duplicate

- (FMInstance *)duplicateInstance:(FMInstance *)instance error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    FMInstance *copy = [self instanceNamed:[instance.name stringByAppendingString:@" copy"] externalPath:nil error:error];
    if (!copy) return nil;
    copy.beta = instance.beta;
    [copy save];
    // The new instance's empty macro folder makes way for the copy.
    [fm removeItemAtPath:copy.macroPath error:nil];
    BOOL ok = [fm copyItemAtPath:instance.macroPath toPath:copy.macroPath error:error];
    NSString *shipped = [instance.path stringByAppendingPathComponent:@"shipped.txt"];
    if (ok && [fm fileExistsAtPath:shipped]) {
        ok = [fm copyItemAtPath:shipped toPath:[copy.path stringByAppendingPathComponent:@"shipped.txt"] error:error];
    }
    if (!ok) {
        [fm removeItemAtPath:copy.path error:nil];
        return nil;
    }
    return copy;
}

#pragma mark Going back

static NSString *FMPreviousPath(FMInstance *instance) {
    return [instance.path stringByAppendingPathComponent:@"previous"];
}

// Copies the files the instance's version shipped, not the user's, into folder/macro, with its commit.
static BOOL FMSnapshot(FMInstance *instance, NSString *folder) {
    NSFileManager *fm = [NSFileManager defaultManager];
    [fm removeItemAtPath:folder error:nil];
    NSString *macro = instance.macroPath;
    NSString *target = [folder stringByAppendingPathComponent:@"macro"];
    NSString *shipped = [NSString stringWithContentsOfFile:[instance.path stringByAppendingPathComponent:@"shipped.txt"]
                                                  encoding:NSUTF8StringEncoding error:nil];
    NSArray *files = shipped.length ? [shipped componentsSeparatedByString:@"\n"] : FMListFiles(macro);
    for (NSString *relative in files) {
        if (!relative.length || FMIsUserData(relative) || [relative containsString:@".."]) continue;
        // Hidden folders like .git, and Python's caches, aren't part of the version.
        if ([relative hasPrefix:@"."] || [relative containsString:@"/."] || [relative containsString:@"__pycache__"]) continue;
        NSString *source = [macro stringByAppendingPathComponent:relative];
        if (![fm attributesOfItemAtPath:source error:nil]) continue;
        NSString *copy = [target stringByAppendingPathComponent:relative];
        if (![fm createDirectoryAtPath:copy.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:nil]
            || ![fm copyItemAtPath:source toPath:copy error:nil]) {
            [fm removeItemAtPath:folder error:nil];
            return NO;
        }
    }
    if (!FMIsMacro(target)) {
        [fm removeItemAtPath:folder error:nil];
        return NO;
    }
    NSString *commit = instance.commit;
    if (commit) FMWriteCommit(commit, [folder stringByAppendingPathComponent:@"updated_commit.txt"], nil);
    return YES;
}

// Before another version goes in, the current one is kept. If it can't be, the install goes ahead anyway.
- (void)keepPreviousOf:(FMInstance *)instance {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *previous = FMPreviousPath(instance), *fresh = [previous stringByAppendingString:@".new"];
    if (!FMSnapshot(instance, fresh)) return;
    [fm removeItemAtPath:previous error:nil];
    [fm moveItemAtPath:fresh toPath:previous error:nil];
}

- (NSString *)previousVersionOf:(FMInstance *)instance {
    NSString *previous = FMPreviousPath(instance);
    NSString *version = [[NSString stringWithContentsOfFile:[previous stringByAppendingPathComponent:@"macro/src/webapp/version.txt"]
                                                   encoding:NSUTF8StringEncoding error:nil]
                         stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]];
    if (!version.length) return nil;
    NSString *marker = [previous stringByAppendingPathComponent:@"updated_commit.txt"];
    FMMoveCommitNote(previous, [previous stringByAppendingPathComponent:@"macro"], marker);
    NSString *commit = FMReadCommit(marker);
    // Nothing to go back to when it's the same as what's installed.
    if ([version isEqualToString:instance.version ?: @""] && ((!commit && !instance.commit) || [commit isEqualToString:instance.commit])) return nil;
    return commit ? [NSString stringWithFormat:@"%@, commit %@", version, [commit substringToIndex:7]] : version;
}

- (BOOL)goBack:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *previous = FMPreviousPath(instance), *current = [previous stringByAppendingString:@".new"];
    progress(-1, @"Keeping the current version");
    if (!FMSnapshot(instance, current)) {
        if (error) *error = FMError(@"The launcher couldn't keep a copy of the current version, so nothing changed. Check there's free disk space.");
        return NO;
    }
    progress(-1, @"Installing files");
    if (![self copyRelease:[previous stringByAppendingPathComponent:@"macro"] into:instance error:error]) {
        [fm removeItemAtPath:current error:nil];
        return NO;
    }
    NSString *marker = [previous stringByAppendingPathComponent:@"updated_commit.txt"];
    FMMoveCommitNote(previous, [previous stringByAppendingPathComponent:@"macro"], marker);
    [fm removeItemAtPath:FMCommitMarker(instance.macroPath) error:nil];
    [fm copyItemAtPath:marker toPath:FMCommitMarker(instance.macroPath) error:nil];
    // A note that hasn't moved yet belongs to the version just replaced.
    [fm removeItemAtPath:[instance.path stringByAppendingPathComponent:@"commit.txt"] error:nil];
    // The version it was on becomes the one to go back to.
    [fm removeItemAtPath:previous error:nil];
    [fm moveItemAtPath:current toPath:previous error:nil];
    return YES;
}

#pragma mark Backups

- (BOOL)backUp:(FMInstance *)instance to:(NSString *)zipPath error:(NSError **)error {
    if (!FMIsMacro(instance.macroPath)) {
        if (error) *error = FMError(@"This instance's files are missing, so there's nothing to back up.");
        return NO;
    }
    [[NSFileManager defaultManager] removeItemAtPath:zipPath error:nil];
    return FMRun(@"/usr/bin/ditto", @[@"-c", @"-k", @"--keepParent", @"--norsrc", @"--noextattr", instance.macroPath, zipPath], error);
}

- (FMInstance *)restoreBackup:(NSString *)zipPath error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *folder = [[self.root stringByAppendingPathComponent:@"downloads"] stringByAppendingPathComponent:[NSUUID UUID].UUIDString];
    BOOL unpacked = FMUnpackZip(zipPath, folder, nil);
    // The Fuzzy Macro folder is the zip's top folder, or the zip itself.
    NSString *found = unpacked && FMIsMacro(folder) ? folder : nil;
    for (NSString *name in [fm contentsOfDirectoryAtPath:folder error:nil]) {
        NSString *path = [folder stringByAppendingPathComponent:name];
        if (unpacked && !found && ![name hasPrefix:@"."] && FMIsMacro(path)) found = path;
    }
    if (!found) {
        [fm removeItemAtPath:folder error:nil];
        if (error) *error = FMError(@"That zip isn't a backup of Fuzzy Macro.");
        return nil;
    }
    FMInstance *instance = [self instanceNamed:zipPath.lastPathComponent.stringByDeletingPathExtension externalPath:nil error:error];
    BOOL ok = instance && [fm removeItemAtPath:instance.macroPath error:error] && [fm moveItemAtPath:found toPath:instance.macroPath error:error];
    [fm removeItemAtPath:folder error:nil];
    if (!ok) {
        if (instance) [fm removeItemAtPath:instance.path error:nil];
        return nil;
    }
    return instance;
}

#pragma mark Profiles

static NSString *FMProfilesPath(FMInstance *instance) {
    return [instance.macroPath stringByAppendingPathComponent:@"settings/profiles"];
}

// The folder in an unpacked zip that holds the profile folders: its "profiles" folder when it has one.
static NSString *FMProfileRoot(NSString *unpacked) {
    NSString *inner = [unpacked stringByAppendingPathComponent:@"profiles"];
    BOOL directory = NO;
    return [[NSFileManager defaultManager] fileExistsAtPath:inner isDirectory:&directory] && directory ? inner : unpacked;
}

- (BOOL)exportProfilesFor:(FMInstance *)instance to:(NSString *)zipPath error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    if (![fm contentsOfDirectoryAtPath:FMProfilesPath(instance) error:nil].count) {
        if (error) *error = FMError(@"This instance has no profiles yet. Launch Fuzzy Macro once to create them.");
        return NO;
    }
    [fm removeItemAtPath:zipPath error:nil];
    return FMRun(@"/usr/bin/ditto", @[@"-c", @"-k", @"--keepParent", @"--norsrc", @"--noextattr", FMProfilesPath(instance), zipPath], error);
}

- (NSString *)unpackProfiles:(NSString *)zipPath error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *folder = [[self.root stringByAppendingPathComponent:@"downloads"] stringByAppendingPathComponent:[NSUUID UUID].UUIDString];
    if (!FMUnpackZip(zipPath, folder, error)) {
        [fm removeItemAtPath:folder error:nil];
        return nil;
    }
    // A shared zip can hold links to files outside the profile, which the macro and debug export would read.
    NSMutableArray *links = [NSMutableArray array];
    NSDirectoryEnumerator *walk = [fm enumeratorAtPath:folder];
    for (NSString *relative in walk) {
        if ([walk.fileAttributes[NSFileType] isEqualToString:NSFileTypeSymbolicLink]) [links addObject:relative];
    }
    for (NSString *relative in links) [fm removeItemAtPath:[folder stringByAppendingPathComponent:relative] error:nil];
    if (![self profileNamesIn:folder].count) {
        [fm removeItemAtPath:folder error:nil];
        if (error) *error = FMError(@"That zip doesn't hold any profiles.");
        return nil;
    }
    return folder;
}

// A profile is a folder with its settings in it.
static NSArray<NSString *> *FMProfileNames(NSString *root) {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSMutableArray *names = [NSMutableArray array];
    for (NSString *name in [fm contentsOfDirectoryAtPath:root error:nil]) {
        NSString *path = [root stringByAppendingPathComponent:name];
        if (![name hasPrefix:@"."] && ([fm fileExistsAtPath:[path stringByAppendingPathComponent:@"settings.txt"]]
                                       || [fm fileExistsAtPath:[path stringByAppendingPathComponent:@"generalsettings.txt"]])) {
            [names addObject:name];
        }
    }
    return names;
}

- (NSArray<NSString *> *)profileNamesIn:(NSString *)unpacked {
    return FMProfileNames(FMProfileRoot(unpacked));
}

- (NSArray<NSString *> *)profileNamesFor:(FMInstance *)instance {
    return FMProfileNames(FMProfilesPath(instance));
}

- (BOOL)instance:(FMInstance *)instance hasProfileNamed:(NSString *)name {
    return [[NSFileManager defaultManager] fileExistsAtPath:[FMProfilesPath(instance) stringByAppendingPathComponent:name]];
}

- (BOOL)importProfilesFrom:(NSString *)unpacked into:(FMInstance *)instance error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *root = FMProfileRoot(unpacked);
    NSString *profiles = FMProfilesPath(instance);
    if (![fm createDirectoryAtPath:profiles withIntermediateDirectories:YES attributes:nil error:error]) return NO;
    for (NSString *name in [self profileNamesIn:unpacked]) {
        NSString *target = [profiles stringByAppendingPathComponent:name];
        if ([fm fileExistsAtPath:target] && ![fm trashItemAtURL:[NSURL fileURLWithPath:target] resultingItemURL:nil error:error]) return NO;
        if (![fm copyItemAtPath:[root stringByAppendingPathComponent:name] toPath:target error:error]) return NO;
        // Imported files count as new, so syncing doesn't put another instance's older copy over them.
        for (NSString *relative in FMListFiles(target)) {
            [fm setAttributes:@{NSFileModificationDate: [NSDate date]} ofItemAtPath:[target stringByAppendingPathComponent:relative] error:nil];
        }
    }
    return YES;
}

// Which instances share each profile, and how: profileLinks in the settings maps a profile's name to a
// dictionary of instance folder to "both", "send" or "receive". An instance that isn't there doesn't share it.
- (NSString *)syncModeOf:(NSString *)profile in:(FMInstance *)instance {
    NSDictionary *links = [self settings][@"profileLinks"];
    NSDictionary *modes = [links isKindOfClass:[NSDictionary class]] ? links[profile] : nil;
    NSString *mode = [modes isKindOfClass:[NSDictionary class]] ? modes[instance.folder] : nil;
    return [mode isKindOfClass:[NSString class]] ? mode : nil;
}

- (void)setSyncMode:(NSString *)mode ofProfile:(NSString *)profile in:(FMInstance *)instance {
  @synchronized (self) {
    NSMutableDictionary *settings = [self settings];
    NSMutableDictionary *links = [settings[@"profileLinks"] isKindOfClass:[NSDictionary class]] ? [settings[@"profileLinks"] mutableCopy] : [NSMutableDictionary dictionary];
    NSMutableDictionary *modes = [links[profile] isKindOfClass:[NSDictionary class]] ? [links[profile] mutableCopy] : [NSMutableDictionary dictionary];
    if (mode) modes[instance.folder] = mode; else [modes removeObjectForKey:instance.folder];
    if (modes.count) links[profile] = modes; else [links removeObjectForKey:profile];
    settings[@"profileLinks"] = links;
    [self saveSettings:settings];
  }
}

- (BOOL)deleteProfile:(NSString *)name from:(FMInstance *)instance error:(NSError **)error {
    NSURL *folder = [NSURL fileURLWithPath:[FMProfilesPath(instance) stringByAppendingPathComponent:name]];
    if (![[NSFileManager defaultManager] trashItemAtURL:folder resultingItemURL:nil error:error]) return NO;
    [self setSyncMode:nil ofProfile:name in:instance];
    return YES;
}

// For each shared profile, the newest copy of each of its files among the instances that send it goes to
// the ones that receive it. A file is only replaced by a newer one, and nothing is deleted. Returns how many
// profiles changed.
- (NSUInteger)syncProfilesSkipping:(NSString *)skipFolder {
  @synchronized (self) {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSDictionary *links = [self settings][@"profileLinks"];
    if (![links isKindOfClass:[NSDictionary class]]) return 0;
    NSMutableDictionary<NSString *, FMInstance *> *byFolder = [NSMutableDictionary dictionary];
    for (FMInstance *instance in [self instances]) {
        if ([fm fileExistsAtPath:instance.macroPath]) byFolder[instance.folder] = instance;
    }
    NSMutableSet<NSString *> *changed = [NSMutableSet set];
    for (NSString *name in links) {
        NSDictionary *modes = links[name];
        if (![modes isKindOfClass:[NSDictionary class]]) continue;
        NSMutableDictionary<NSString *, NSDictionary *> *newest = [NSMutableDictionary dictionary];
        for (NSString *folder in modes) {
            if (!byFolder[folder] || [modes[folder] isEqual:@"receive"]) continue;
            NSString *root = [FMProfilesPath(byFolder[folder]) stringByAppendingPathComponent:name];
            for (NSString *relative in FMListFiles(root)) {
                NSDate *date = [fm attributesOfItemAtPath:[root stringByAppendingPathComponent:relative] error:nil][NSFileModificationDate];
                NSDictionary *best = newest[relative];
                if (date && (!best || [date compare:best[@"date"]] == NSOrderedDescending)) newest[relative] = @{@"date": date, @"root": root};
            }
        }
        for (NSString *folder in modes) {
            if (!byFolder[folder] || [modes[folder] isEqual:@"send"] || [folder isEqualToString:skipFolder]) continue;
            NSString *root = [FMProfilesPath(byFolder[folder]) stringByAppendingPathComponent:name];
            [newest enumerateKeysAndObjectsUsingBlock:^(NSString *relative, NSDictionary *best, BOOL *stop) {
                if ([best[@"root"] isEqualToString:root]) return;
                NSString *target = [root stringByAppendingPathComponent:relative];
                NSDate *have = [fm attributesOfItemAtPath:target error:nil][NSFileModificationDate];
                if (have && [best[@"date"] timeIntervalSinceDate:have] <= 1) return;
                // Copied beside it first, so a copy that fails leaves the profile as it was.
                NSString *temporary = [target stringByAppendingString:@".sync"];
                [fm createDirectoryAtPath:target.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:nil];
                [fm removeItemAtPath:temporary error:nil];
                if (![fm copyItemAtPath:[best[@"root"] stringByAppendingPathComponent:relative] toPath:temporary error:nil]) return;
                [fm setAttributes:@{NSFileModificationDate: best[@"date"]} ofItemAtPath:temporary error:nil];
                BOOL done = have ? [fm replaceItemAtURL:[NSURL fileURLWithPath:target] withItemAtURL:[NSURL fileURLWithPath:temporary]
                                         backupItemName:nil options:0 resultingItemURL:nil error:nil]
                                 : [fm moveItemAtPath:temporary toPath:target error:nil];
                if (done) [changed addObject:name];
            }];
        }
    }
    return changed.count;
  }
}

#pragma mark Health check

- (NSArray<NSDictionary *> *)healthCheckFor:(FMInstance *)instance {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSMutableArray *checks = [NSMutableArray array];
    void (^add)(NSString *, BOOL, NSString *) = ^(NSString *name, BOOL ok, NSString *detail) {
        [checks addObject:@{@"name": name, @"ok": @(ok), @"detail": detail}];
    };
    NSString *version = instance.version;
    add(@"Fuzzy Macro files", version != nil, version ? [@"Version " stringByAppendingString:version]
                                                      : @"The files are missing. Change Version or Repair Install puts them back.");
    add(@"This Mac", self.platform != nil, self.platform ? @"Fuzzy Macro can run here." : self.unsupportedReason);
    NSDictionary *warning = [self warningForVersion:version];
    if (warning) add(warning[@"name"], NO, warning[@"health"]);

    if (![fm attributesOfItemAtPath:self.environmentPath error:nil]) {
        add(@"Python environment", YES, @"Not installed yet. It downloads the first time you launch.");
    } else {
        NSString *python = [[FMOutput([self.environmentPath stringByAppendingPathComponent:@"bin/python"], @[@"--version"])
                             stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]] copy];
        add(@"Python environment", python.length > 0, python.length ? python
            : @"fuzzy-macro-env in your home folder doesn't work. Repair Environment replaces it.");
    }

    for (FMPermission *permission in FMPermissions()) {
        add(permission.name, permission.granted || !permission.required, permission.granted ? @"Allowed" : @"Not allowed. Open Setup to allow it.");
    }

    if (FMChromeInstalled()) {
        BOOL blocked = FMChromeBlocked();
        add(@"Google Chrome access", !blocked, blocked ? @"macOS blocks the launcher from Chrome's files. In System Settings, Privacy & Security, "
                                                        "Files & Folders, turn on Google Chrome under Fuzzy Macro Launcher."
                                                      : @"Allowed");
    }

    NSString *home = NSHomeDirectory();
    BOOL roblox = [fm fileExistsAtPath:@"/Applications/Roblox.app"] || [fm fileExistsAtPath:[home stringByAppendingPathComponent:@"Applications/Roblox.app"]];
    add(@"Roblox", roblox, roblox ? @"Installed" : @"Roblox isn't in your Applications folder. Install it from roblox.com.");

    // 1080p mode runs Roblox on Fuzzy Display, which ships inside the macro.
    NSString *general = [NSString stringWithContentsOfFile:[instance.macroPath stringByAppendingPathComponent:
                         [NSString stringWithFormat:@"settings/profiles/%@/generalsettings.txt", FMCurrentProfile(instance)]]
                                                  encoding:NSUTF8StringEncoding error:nil];
    if ([[general componentsSeparatedByString:@"\n"] containsObject:@"use_1080p_virtual_display=True"]) {
        NSString *assets = [instance.macroPath stringByAppendingPathComponent:@"assets/fuzzy-display"];
        NSDictionary *manifest = FMReadJSON([assets stringByAppendingPathComponent:@"manifest.json"]);
        BOOL intact = [manifest isKindOfClass:[NSDictionary class]] && [manifest[@"sha256"] isKindOfClass:[NSString class]]
            && [FMSHA256([assets stringByAppendingPathComponent:@"FuzzyDisplay.tar.gz"]) isEqualToString:manifest[@"sha256"]];
        BOOL recent = [NSProcessInfo processInfo].operatingSystemVersion.majorVersion >= 13;
        add(@"Fuzzy Display", intact && recent, !recent ? @"1080p mode needs macOS 13 or later. Turn it off in the macro's settings."
            : intact ? @"Ready for 1080p mode" : @"Its files are missing or damaged. Repair Install puts them back.");
    }

    double gigabytes =[[fm attributesOfFileSystemForPath:self.root error:nil][NSFileSystemFreeSize] doubleValue] / 1e9;
    add(@"Disk space", gigabytes >= 1, [NSString stringWithFormat:@"%.1f GB free%@", gigabytes,
                                        gigabytes >= 1 ? @"" : @". Free some space so updates can install."]);
    return checks;
}

#pragma mark Warnings and reports

static NSString *FMFill(NSString *text, NSString *version) {
    return [text stringByReplacingOccurrencesOfString:@"{version}" withString:version ?: @""];
}

// "27.3" is 27.3.0, so the versions compare the way FMCompareVersions expects.
static NSString *FMFullVersion(NSString *version) {
    NSUInteger dots = [version componentsSeparatedByString:@"."].count - 1;
    return dots == 1 ? [version stringByAppendingString:@".0"] : version;
}

// Whether value is from or after the range's "from" and before its "before". Either can be left out.
static BOOL FMInRange(NSString *value, NSDictionary *range, NSString *(^normalize)(NSString *)) {
    if (![range isKindOfClass:[NSDictionary class]]) return YES;
    NSString *from = range[@"from"], *before = range[@"before"];
    if ([from isKindOfClass:[NSString class]] && FMCompareVersions(value, normalize(from)) == NSOrderedAscending) return NO;
    if ([before isKindOfClass:[NSString class]] && FMCompareVersions(value, normalize(before)) != NSOrderedAscending) return NO;
    return YES;
}

- (NSString *)warningsCache { return [self.root stringByAppendingPathComponent:@"compat.json"]; }

// The list from the last time GitHub answered, or the one inside the app.
- (NSArray *)warningList {
    for (NSString *path in @[[self warningsCache], [[NSBundle mainBundle] pathForResource:@"compat" ofType:@"json"] ?: @""]) {
        NSDictionary *file = FMReadJSON(path);
        if ([file isKindOfClass:[NSDictionary class]] && [file[@"macos"] isKindOfClass:[NSArray class]]) return file[@"macos"];
    }
    return @[];
}

- (void)refreshWarnings {
    NSData *data = FMGet(WarningsURL, nil);
    NSDictionary *file = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
    if ([file isKindOfClass:[NSDictionary class]] && [file[@"macos"] isKindOfClass:[NSArray class]]) [data writeToFile:[self warningsCache] atomically:YES];
}

- (NSDictionary *)warningForVersion:(NSString *)version {
    if (!version) return nil;
    NSOperatingSystemVersion os = [NSProcessInfo processInfo].operatingSystemVersion;
    NSString *system = [NSString stringWithFormat:@"%ld.%ld.%ld", (long)os.majorVersion, (long)os.minorVersion, (long)os.patchVersion];
    for (NSDictionary *entry in [self warningList]) {
        if (![entry isKindOfClass:[NSDictionary class]]) continue;
        if (![entry[@"name"] isKindOfClass:[NSString class]] || ![entry[@"title"] isKindOfClass:[NSString class]]
            || ![entry[@"message"] isKindOfClass:[NSString class]] || ![entry[@"health"] isKindOfClass:[NSString class]]) continue;
        if (!FMInRange(system, entry[@"os"], ^NSString *(NSString *v) { return FMFullVersion(v); })) continue;
        if (!FMInRange(version, entry[@"versions"], ^NSString *(NSString *v) { return v; })) continue;
        return @{@"name": entry[@"name"], @"title": entry[@"title"], @"message": FMFill(entry[@"message"], version),
                 @"health": FMFill(entry[@"health"], version)};
    }
    return nil;
}

static NSString *FMDuration(NSTimeInterval seconds) {
    long total = (long)seconds, hours = total / 3600, minutes = total % 3600 / 60;
    if (hours) return [NSString stringWithFormat:@"%ldh %ldm", hours, minutes];
    if (minutes) return [NSString stringWithFormat:@"%ldm", minutes];
    return [NSString stringWithFormat:@"%lds", total];
}

NSArray<NSString *> *FMRunLines(NSDictionary *run, BOOL runningNow) {
    NSDate *start = [NSDate dateWithTimeIntervalSince1970:[run[@"start"] doubleValue]];
    NSDateFormatter *format = [NSDateFormatter new];
    [format setLocalizedDateFormatFromTemplate:@"MMMdjmm"];
    NSMutableArray *head = [NSMutableArray arrayWithObject:[format stringFromDate:start]];
    NSString *result = run[@"result"];
    if (run[@"end"]) [head addObject:FMDuration([run[@"end"] doubleValue] - [run[@"start"] doubleValue])];
    else if (runningNow) [head addObject:FMDuration(-start.timeIntervalSinceNow)];
    if ([run[@"version"] length]) [head addObject:run[@"version"]];
    NSDictionary *started = @{@"schedule": @"Started by the schedule", @"restart": @"Started again after an error",
                              @"link": @"Started from a link", @"keepRunning": @"Started by Keep Running"};
    NSDictionary *ended = @{@"closed": @"Closed", @"schedule": @"Closed on schedule", @"error": @"Stopped with an error",
                            @"exited": @"Ended on its own"};
    NSString *how = ended[result] ?: runningNow ? @"Running now" : @"The launcher closed while it ran";
    return @[[head componentsJoinedByString:@"  ·  "], [NSString stringWithFormat:@"%@. %@.", started[run[@"reason"]] ?: @"Started by you", how]];
}

- (NSString *)reportFor:(FMInstance *)instance checks:(NSArray<NSDictionary *> *)checks running:(BOOL)running {
    NSOperatingSystemVersion os = [NSProcessInfo processInfo].operatingSystemVersion;
    NSMutableArray *lines = [NSMutableArray array];
    [lines addObject:[@"Fuzzy Macro Launcher " stringByAppendingString:self.launcherVersion]];
    [lines addObject:[NSString stringWithFormat:@"macOS %ld.%ld.%ld, %@", (long)os.majorVersion, (long)os.minorVersion,
                      (long)os.patchVersion, self.platform ?: @"not supported"]];
    NSString *commit = instance.commit;
    [lines addObject:[NSString stringWithFormat:@"Fuzzy Macro %@%@%@%@", instance.version ?: @"not installed",
                      instance.beta ? @", betas on" : @"", commit ? [@", from commit " stringByAppendingString:[commit substringToIndex:MIN(7, commit.length)]] : @"",
                      instance.externalPath ? @", a copy that was already on this Mac" : @""]];
    [lines addObject:@""];
    for (NSDictionary *check in checks) {
        [lines addObject:[NSString stringWithFormat:@"%@  %@: %@", [check[@"ok"] boolValue] ? @"OK" : @"Problem", check[@"name"], check[@"detail"]]];
    }
    NSArray *runs = [instance.runs subarrayWithRange:NSMakeRange(instance.runs.count > 3 ? instance.runs.count - 3 : 0,
                                                                  MIN(3, instance.runs.count))];
    if (runs.count) {
        [lines addObject:@""];
        [lines addObject:@"Last runs"];
        for (NSDictionary *run in [runs reverseObjectEnumerator]) {
            [lines addObject:[FMRunLines(run, running && run == runs.lastObject) componentsJoinedByString:@". "]];
        }
    }
    return [lines componentsJoinedByString:@"\n"];
}

#pragma mark Launcher update

- (NSString *)launcherVersion {
    return [NSBundle mainBundle].infoDictionary[@"CFBundleShortVersionString"] ?: @"0.0.0";
}

- (FMLauncherUpdate *)launcherUpdate:(NSError **)error {
    NSString *tag = FMFinalURL(LauncherLatestPage, error).lastPathComponent;
    NSString *version = [tag hasPrefix:@"v"] ? [tag substringFromIndex:1] : tag;
    NSInteger parts[3];
    NSString *letter;
    if (!version || !FMParseVersion(version, parts, &letter) || FMCompareVersions(version, self.launcherVersion) != NSOrderedDescending) return nil;
    FMLauncherUpdate *update = [FMLauncherUpdate new];
    update.version = version;
    update.url = [NSString stringWithFormat:@"%@/%@/Fuzzy-Macro-Launcher-%@-macOS.zip", LauncherDownloadURL, tag, version];
    // What's new is only on the API. Without it, the update is still offered.
    NSData *data = FMGet([LauncherReleaseAPI stringByAppendingString:tag], nil);
    NSDictionary *release = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
    if ([release isKindOfClass:[NSDictionary class]] && [release[@"body"] isKindOfClass:[NSString class]]) update.notes = release[@"body"];
    return update;
}

- (BOOL)installLauncherUpdate:(FMLauncherUpdate *)update progress:(FMProgress)progress error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *app = [NSBundle mainBundle].bundlePath;
    if (![fm isWritableFileAtPath:app.stringByDeletingLastPathComponent]) {
        if (error) *error = FMError([NSString stringWithFormat:@"The launcher can't replace itself in %@. Move it to your Applications folder first.",
                                     app.stringByDeletingLastPathComponent.lastPathComponent]);
        return NO;
    }
    NSString *downloads = [self.root stringByAppendingPathComponent:@"downloads"];
    NSString *zip = [downloads stringByAppendingPathComponent:@"launcher.zip"];
    if (!FMDownloadFile(update.url, zip, [@"Downloading launcher " stringByAppendingString:update.version], progress, error)) return NO;

    progress(-1, @"Preparing the update");
    NSString *unpacked = [downloads stringByAppendingPathComponent:[NSUUID UUID].UUIDString];
    BOOL ok = FMUnpackZip(zip, unpacked, error);
    [fm removeItemAtPath:zip error:nil];
    NSString *fresh = [unpacked stringByAppendingPathComponent:app.lastPathComponent];
    if (ok && ![fm fileExistsAtPath:fresh]) {
        ok = NO;
        if (error) *error = FMError(@"The download didn't contain the launcher.");
    }
    if (!ok) {
        [fm removeItemAtPath:unpacked error:nil];
        return NO;
    }

    // Once this app has quit: the new copy is made beside the old one, the old one goes to the Trash, and
    // the new one takes its place and opens. If the copy fails, the old one stays.
    NSString *script = @"while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; "
        "ditto \"$2\" \"$3.new\" && mv \"$3\" \"$HOME/.Trash/Fuzzy Macro Launcher $(date +%s).app\" && mv \"$3.new\" \"$3\"; "
        "rm -rf \"$4\"; open \"$3\"";
    NSTask *task = [NSTask new];
    task.launchPath = @"/bin/sh";
    task.arguments = @[@"-c", script, @"sh", [NSString stringWithFormat:@"%d", [NSProcessInfo processInfo].processIdentifier], fresh, app, unpacked];
    task.standardOutput = [NSFileHandle fileHandleWithNullDevice];
    task.standardError = [NSFileHandle fileHandleWithNullDevice];
    @try {
        [task launch];
    } @catch (NSException *exception) {
        if (error) *error = FMError(exception.reason);
        return NO;
    }
    return YES;
}

#pragma mark Manifest

// The newest runtimes.json, or the last one fetched when offline. FUZZY_LAUNCHER_MANIFEST points
// at another URL or file, for testing runtimes before they're published. newest refuses the one kept for
// offline use.
- (NSDictionary *)manifest:(NSError **)error {
    return [self manifestNewest:NO error:error];
}

- (NSDictionary *)manifestNewest:(BOOL)newest error:(NSError **)error {
    NSString *cache = [self.root stringByAppendingPathComponent:@"runtimes.json"];
    NSString *source = [NSProcessInfo processInfo].environment[@"FUZZY_LAUNCHER_MANIFEST"] ?: ManifestURL;
    NSData *data = [source hasPrefix:@"http"] ? FMGet(source, nil) : [NSData dataWithContentsOfFile:source];
    NSDictionary *manifest = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
    if ([manifest isKindOfClass:[NSDictionary class]] && [manifest[@"platforms"] isKindOfClass:[NSDictionary class]]) {
        [data writeToFile:cache atomically:YES];
        return manifest;
    }
    manifest = newest ? nil : FMReadJSON(cache);
    if (!manifest && error) *error = FMError(@"Couldn't reach GitHub. Check your internet connection.");
    return manifest;
}

// This Mac's runtimes.json entry, when it can run the version.
- (NSDictionary *)platformForVersion:(NSString *)version manifest:(NSDictionary *)manifest {
    NSDictionary *entry = self.platform ? manifest[@"platforms"][self.platform] : nil;
    if (![entry isKindOfClass:[NSDictionary class]] || !version) return nil;
    return FMCompareVersions(entry[@"from"], version) != NSOrderedDescending ? entry : nil;
}

#pragma mark Releases

- (NSArray<FMRelease *> *)releases:(NSError **)error {
    NSDictionary *manifest = [self manifest:error];
    if (!manifest) return nil;
    NSData *data = FMGetCached(ReleasesAPI, [self.root stringByAppendingPathComponent:@"releases.json"], error);
    NSArray *list = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
    if (![list isKindOfClass:[NSArray class]]) {
        if (data && error) *error = FMError(@"GitHub sent a list of versions the launcher couldn't read.");
        return nil;
    }
    NSMutableArray *releases = [NSMutableArray array];
    for (NSDictionary *item in list) {
        NSString *tag = item[@"tag_name"];
        NSInteger parts[3];
        NSString *letter;
        // Other releases, like the one holding images, aren't versions.
        if (![tag isKindOfClass:[NSString class]] || !FMParseVersion(tag, parts, &letter)) continue;
        if (![self platformForVersion:tag manifest:manifest]) continue;
        FMRelease *release = [FMRelease new];
        release.tag = tag;
        release.beta = [item[@"prerelease"] boolValue];
        release.notes = [item[@"body"] isKindOfClass:[NSString class]] ? item[@"body"] : @"";
        [releases addObject:release];
    }
    [releases sortUsingComparator:^NSComparisonResult(FMRelease *a, FMRelease *b) {
        return FMCompareVersions(b.tag, a.tag);
    }];
    return releases;
}

#pragma mark Commits

- (NSArray<NSString *> *)branches:(NSError **)error {
    NSString *url = [MacroAPI stringByAppendingString:@"/branches?per_page=100"];
    NSData *data = FMGetCached(url, [self.root stringByAppendingPathComponent:@"branches.json"], error);
    NSArray *list = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
    if (![list isKindOfClass:[NSArray class]]) {
        if (data && error) *error = FMError(@"GitHub sent a list of branches the launcher couldn't read.");
        return nil;
    }
    NSMutableArray *names = [NSMutableArray array];
    for (NSDictionary *item in list) {
        if ([item[@"name"] isKindOfClass:[NSString class]]) [names addObject:item[@"name"]];
    }
    // Where releases are made from, so it's the first thing offered.
    if ([names containsObject:@"main"]) {
        [names removeObject:@"main"];
        [names insertObject:@"main" atIndex:0];
    }
    return names;
}

- (NSArray<FMCommit *> *)commitsOnBranch:(NSString *)branch error:(NSError **)error {
    NSString *query = [branch stringByAddingPercentEncodingWithAllowedCharacters:[NSCharacterSet alphanumericCharacterSet]];
    NSString *url = [NSString stringWithFormat:@"%@/commits?per_page=50&sha=%@", MacroAPI, query];
    NSData *data = FMGetCached(url, [self.root stringByAppendingPathComponent:[NSString stringWithFormat:@"commits-%@.json", query]], error);
    NSArray *list = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
    if (![list isKindOfClass:[NSArray class]]) {
        if (data && error) *error = FMError(@"GitHub sent a list of commits the launcher couldn't read.");
        return nil;
    }
    NSMutableArray *commits = [NSMutableArray array];
    for (NSDictionary *item in list) {
        NSString *sha = item[@"sha"];
        NSDictionary *info = item[@"commit"];
        if (![sha isKindOfClass:[NSString class]] || sha.length < 7 || ![info isKindOfClass:[NSDictionary class]]) continue;
        FMCommit *commit = [FMCommit new];
        commit.sha = sha;
        commit.summary = [[info[@"message"] componentsSeparatedByString:@"\n"] firstObject] ?: @"";
        NSString *date = info[@"author"][@"date"];
        commit.date = [date isKindOfClass:[NSString class]] && date.length >= 10 ? [date substringToIndex:10] : @"";
        [commits addObject:commit];
    }
    return commits;
}

// A .fuzzignore line, which follows .gitignore's rules, as a regex over a path inside the macro.
static NSRegularExpression *FMIgnorePattern(NSString *glob) {
    BOOL anchored = [glob containsString:@"/"];
    if ([glob hasPrefix:@"/"]) glob = [glob substringFromIndex:1];
    NSMutableString *regex = [NSMutableString stringWithString:anchored ? @"^" : @"(?:^|/)"];
    for (NSUInteger i = 0; i < glob.length; i++) {
        unichar c = [glob characterAtIndex:i];
        NSString *rest = [glob substringFromIndex:i];
        NSRange end = c == '[' && rest.length > 2 ? [rest rangeOfString:@"]" options:0 range:NSMakeRange(2, rest.length - 2)]
                                                  : NSMakeRange(NSNotFound, 0);
        if ([rest hasPrefix:@"**/"]) {
            [regex appendString:@"(?:.*/)?"];
            i += 2;
        } else if ([rest hasPrefix:@"**"]) {
            [regex appendString:@".*"];
            i += 1;
        } else if (c == '*') {
            [regex appendString:@"[^/]*"];
        } else if (c == '?') {
            [regex appendString:@"[^/]"];
        } else if (end.location != NSNotFound) {
            NSString *set = [rest substringWithRange:NSMakeRange(1, end.location - 1)];
            if ([set hasPrefix:@"!"]) set = [@"^" stringByAppendingString:[set substringFromIndex:1]];
            [regex appendFormat:@"[%@]", set];
            i += end.location;
        } else {
            if (c == '\\' && i + 1 < glob.length) c = [glob characterAtIndex:++i];
            [regex appendString:[NSRegularExpression escapedPatternForString:[NSString stringWithCharacters:&c length:1]]];
        }
    }
    [regex appendString:@"$"];
    return [NSRegularExpression regularExpressionWithPattern:regex options:0 error:nil];
}

// The files a release ships: all but those its .fuzzignore lists. GitHub's source archives hold every
// tracked file, so the launcher leaves them out the way the macro's release build does.
static NSArray<NSString *> *FMReleaseFiles(NSString *source) {
    NSArray<NSString *> *files = FMListFiles(source);
    NSString *text = [NSString stringWithContentsOfFile:[source stringByAppendingPathComponent:@".fuzzignore"]
                                               encoding:NSUTF8StringEncoding error:nil];
    NSMutableArray *rules = [NSMutableArray array];
    for (NSString *raw in [text componentsSeparatedByCharactersInSet:[NSCharacterSet newlineCharacterSet]]) {
        NSString *line = [raw stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceCharacterSet]];
        if (!line.length || [line hasPrefix:@"#"]) continue;
        BOOL keep = [line hasPrefix:@"!"];
        if (keep) line = [line substringFromIndex:1];
        BOOL folderOnly = [line hasSuffix:@"/"];
        if (folderOnly) line = [line substringToIndex:line.length - 1];
        NSRegularExpression *pattern = FMIgnorePattern(line);
        if (pattern) [rules addObject:@[pattern, @(keep), @(folderOnly)]];
    }
    return [files filteredArrayUsingPredicate:[NSPredicate predicateWithBlock:^BOOL(NSString *file, NSDictionary *bindings) {
        // Each folder on the way, then the file. As in git, nothing inside a left-out folder comes back.
        NSArray *parts = [file componentsSeparatedByString:@"/"];
        for (NSUInteger depth = 1; depth <= parts.count; depth++) {
            NSString *path = [[parts subarrayWithRange:NSMakeRange(0, depth)] componentsJoinedByString:@"/"];
            BOOL ignored = NO;
            for (NSArray *rule in rules) {
                if ([rule[2] boolValue] && depth == parts.count) continue;
                if ([rule[0] firstMatchInString:path options:0 range:NSMakeRange(0, path.length)]) ignored = ![rule[1] boolValue];
            }
            if (ignored) return NO;
        }
        return YES;
    }]];
}

// Puts a release's files into the instance. Files the previous install shipped and this one
// doesn't are removed; the user's profiles and patterns are kept.
- (BOOL)installRelease:(NSString *)tag into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error {
    // The zip built for the release, which the macro's updater downloads too. Older releases have none.
    NSString *url = [NSString stringWithFormat:@"%@/releases/download/%@/Fuzzy-Macro-%@.zip", MacroRepo, tag, tag];
    NSString *sourceURL = [NSString stringWithFormat:@"%@/archive/refs/tags/%@.zip", MacroRepo, tag];
    // Repair puts the same version back, which isn't a version to go back to.
    BOOL keep = instance.version && (![tag isEqualToString:instance.version] || instance.commit);
    BOOL ok = [self installArchive:url or:sourceURL named:tag message:[@"Downloading Fuzzy Macro " stringByAppendingString:tag]
                              into:instance keepPrevious:keep progress:progress error:error];
    if (ok) {
        [[NSFileManager defaultManager] removeItemAtPath:FMCommitMarker(instance.macroPath) error:nil];
        [[NSFileManager defaultManager] removeItemAtPath:[instance.path stringByAppendingPathComponent:@"commit.txt"] error:nil];
    }
    return ok;
}

- (BOOL)installCommit:(NSString *)sha into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error {
    NSString *url = [NSString stringWithFormat:@"%@/archive/%@.zip", MacroRepo, sha];
    BOOL keep = instance.version && !(instance.commit && [sha hasPrefix:instance.commit]);
    if (![self installArchive:url or:nil named:sha message:[@"Downloading Fuzzy Macro commit " stringByAppendingString:[sha substringToIndex:MIN(7, sha.length)]]
                         into:instance keepPrevious:keep progress:progress error:error]) return NO;
    [[NSFileManager defaultManager] removeItemAtPath:[instance.path stringByAppendingPathComponent:@"commit.txt"] error:nil];
    return FMWriteCommit(sha, FMCommitMarker(instance.macroPath), error);
}

- (BOOL)installArchive:(NSString *)url or:(NSString *)fallback named:(NSString *)name message:(NSString *)message into:(FMInstance *)instance
          keepPrevious:(BOOL)keep progress:(FMProgress)progress error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *downloads = [self.root stringByAppendingPathComponent:@"downloads"];
    NSString *zip = [downloads stringByAppendingPathComponent:[name stringByAppendingString:@".zip"]];
    if (!FMDownloadFile(url, zip, message, progress, fallback ? nil : error)
        && !(fallback && FMDownloadFile(fallback, zip, message, progress, error))) return NO;

    progress(-1, @"Installing files");
    NSString *unpacked = [downloads stringByAppendingPathComponent:[NSUUID UUID].UUIDString];
    BOOL ok = FMUnpackZip(zip, unpacked, error);
    [fm removeItemAtPath:zip error:nil];
    NSArray *top = ok ? [fm contentsOfDirectoryAtPath:unpacked error:nil] : nil;
    if (ok && top.count != 1) {
        ok = NO;
        if (error) *error = FMError(@"The download didn't contain Fuzzy Macro.");
    }
    if (ok && keep) [self keepPreviousOf:instance];
    if (ok) ok = [self copyRelease:[unpacked stringByAppendingPathComponent:top.firstObject] into:instance error:error];
    [fm removeItemAtPath:unpacked error:nil];
    return ok;
}

- (BOOL)copyRelease:(NSString *)source into:(FMInstance *)instance error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *macro = instance.macroPath;
    NSString *shippedPath = [instance.path stringByAppendingPathComponent:@"shipped.txt"];
    NSArray *files = FMReleaseFiles(source);
    NSString *shipped = [NSString stringWithContentsOfFile:shippedPath encoding:NSUTF8StringEncoding error:nil];

    NSMutableSet *removed = [NSMutableSet setWithArray:[shipped componentsSeparatedByString:@"\n"] ?: @[]];
    [removed minusSet:[NSSet setWithArray:files]];
    for (NSString *relative in removed) {
        if (!relative.length || FMIsUserData(relative) || [relative containsString:@".."]) continue;
        [fm removeItemAtPath:[macro stringByAppendingPathComponent:relative] error:nil];
        // Remove folders the deleted file leaves empty.
        for (NSString *dir = relative.stringByDeletingLastPathComponent; dir.length; dir = dir.stringByDeletingLastPathComponent) {
            NSString *path = [macro stringByAppendingPathComponent:dir];
            if ([fm contentsOfDirectoryAtPath:path error:nil].count) break;
            [fm removeItemAtPath:path error:nil];
        }
    }

    for (NSString *relative in files) {
        NSString *target = [macro stringByAppendingPathComponent:relative];
        BOOL exists = [fm fileExistsAtPath:target] || [fm attributesOfItemAtPath:target error:nil];
        if (exists && FMIsUserData(relative)) continue;
        if (![fm createDirectoryAtPath:target.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:error]) {
            return NO;
        }
        if (exists) [fm removeItemAtPath:target error:nil];
        if (![fm copyItemAtPath:[source stringByAppendingPathComponent:relative] toPath:target error:error]) return NO;
    }

    // The macro's updater always replaces these two shipped patterns, since they must match the
    // macro's own AI code.
    NSString *patterns = [macro stringByAppendingPathComponent:@"settings/patterns"];
    for (NSString *name in @[@"blooms_ai.py", @"fuzzy_ai_gather.py"]) {
        NSString *shippedPattern = [source stringByAppendingPathComponent:[@"settings/defaults/patterns" stringByAppendingPathComponent:name]];
        NSString *target = [patterns stringByAppendingPathComponent:name];
        if ([fm fileExistsAtPath:patterns] && [fm fileExistsAtPath:shippedPattern]) {
            [fm removeItemAtPath:target error:nil];
            [fm copyItemAtPath:shippedPattern toPath:target error:nil];
        }
    }
    return [[files componentsJoinedByString:@"\n"] writeToFile:shippedPath atomically:YES encoding:NSUTF8StringEncoding error:error];
}

#pragma mark Python

// Where the environment being replaced stays until the new one is in its place.
- (NSString *)replacedPath { return [self.environmentPath stringByAppendingString:@".replaced"]; }

// attributesOfItemAtPath also finds a link whose target is gone.
static BOOL FMExists(NSString *path) {
    return [[NSFileManager defaultManager] attributesOfItemAtPath:path error:nil] != nil;
}

// The file makes it a venv, so Python leaves out packages installed for the user's own Python. home is where
// the environment's Python is. Python ignores the runtime line, which says which one it is. A venv made by
// Python or install_dependencies.command has another home and no such line.
static BOOL FMWriteConfig(NSString *folder, NSString *environment, NSString *runtime, NSError **error) {
    NSString *config = [NSString stringWithFormat:@"home = %@\ninclude-system-site-packages = false\nruntime = %@\n",
                        [environment stringByAppendingPathComponent:@"bin"], runtime];
    return [config writeToFile:[folder stringByAppendingPathComponent:@"pyvenv.cfg"] atomically:YES
                      encoding:NSUTF8StringEncoding error:error];
}

// The runtimes.json id of the environment the launcher installed, or "" when an older launcher did, which
// didn't note it. nil when there's none or something else made it.
- (NSString *)installedRuntime {
    NSString *env = self.environmentPath;
    // A link means the user keeps the environment somewhere else.
    NSDictionary *attributes = [[NSFileManager defaultManager] attributesOfItemAtPath:env error:nil];
    if (![attributes[NSFileType] isEqualToString:NSFileTypeDirectory]) return nil;
    NSString *config = [NSString stringWithContentsOfFile:[env stringByAppendingPathComponent:@"pyvenv.cfg"]
                                                 encoding:NSUTF8StringEncoding error:nil];
    NSString *home = nil, *runtime = @"";
    NSCharacterSet *space = [NSCharacterSet whitespaceCharacterSet];
    for (NSString *line in [config componentsSeparatedByCharactersInSet:[NSCharacterSet newlineCharacterSet]]) {
        NSRange equals = [line rangeOfString:@"="];
        if (equals.location == NSNotFound) continue;
        NSString *key = [[line substringToIndex:equals.location] stringByTrimmingCharactersInSet:space];
        NSString *value = [[line substringFromIndex:NSMaxRange(equals)] stringByTrimmingCharactersInSet:space];
        if ([key isEqualToString:@"home"]) home = value;
        if ([key isEqualToString:@"runtime"]) runtime = value;
    }
    return [home isEqualToString:[env stringByAppendingPathComponent:@"bin"]] ? runtime : nil;
}

- (BOOL)environmentInUse {
    char root[PATH_MAX];
    if (!realpath(self.environmentPath.fileSystemRepresentation, root)) return NO;
    strlcat(root, "/", sizeof root);
    int count = proc_listallpids(NULL, 0);
    if (count <= 0) return NO;
    // Room for programs that start meanwhile.
    NSMutableData *pids = [NSMutableData dataWithLength:(count + 100) * sizeof(pid_t)];
    count = proc_listallpids(pids.mutableBytes, (int)pids.length);
    for (int i = 0; i < count; i++) {
        char path[PROC_PIDPATHINFO_MAXSIZE];
        if (proc_pidpath(((pid_t *)pids.bytes)[i], path, sizeof path) > 0 && !strncmp(path, root, strlen(root))) return YES;
    }
    return NO;
}

// Programs that were just closed get a few seconds to end.
- (BOOL)requireEnvironmentFree:(NSError **)error {
    if (self.releaseEnvironment) self.releaseEnvironment();
    for (int tries = 0; [self environmentInUse]; tries++) {
        if (tries == 20) {
            if (error) *error = FMError(@"The Python environment is in use. Close every copy of Fuzzy Macro and try again.");
            return NO;
        }
        [NSThread sleepForTimeInterval:0.5];
    }
    return YES;
}

// Finishes a replacement that was cut off: puts the environment back, or trashes the one that was replaced.
// The next one tries again when it can't.
- (void)finishReplacing {
    NSFileManager *fm = [NSFileManager defaultManager];
    if (!FMExists(self.replacedPath)) return;
    if (FMExists(self.environmentPath)) [fm trashItemAtURL:[NSURL fileURLWithPath:self.replacedPath] resultingItemURL:nil error:nil];
    else [fm moveItemAtPath:self.replacedPath toPath:self.environmentPath error:nil];
}

static BOOL FMLibrariesLoad(NSString *python) {
    return [[NSFileManager defaultManager] isExecutableFileAtPath:python] && FMOutput(python, @[@"-I", @"-c", @"import cv2, numpy, eel, gevent, mss, pynput"]);
}

// Downloads the runtime as ~/fuzzy-macro-env. One that's already there stays in place until the new one is
// ready, then goes to the Trash. One that works isn't replaced by one that doesn't.
- (BOOL)installEnvironment:(NSDictionary *)runtime progress:(FMProgress)progress error:(NSError **)error {
    [self finishReplacing];
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *env = self.environmentPath, *replaced = self.replacedPath;
    NSString *fresh = [env stringByAppendingString:@".new"];
    BOOL replacing = FMExists(env);
    if (replacing && FMExists(replaced)) {
        if (error) *error = FMError([NSString stringWithFormat:@"The launcher couldn't move “%@” to the Trash. Delete it and try again.", replaced]);
        return NO;
    }
    if (replacing && ![self requireEnvironmentFree:error]) return NO;
    [fm removeItemAtPath:fresh error:nil];
    BOOL ok = [self fetch:runtime into:fresh message:@"Downloading Python and libraries" progress:progress error:error];
    if (ok && replacing) {
        NSString *python = [fresh stringByAppendingPathComponent:@"bin/python"];
        ok = FMWriteConfig(fresh, fresh, runtime[@"id"], error);
        progress(-1, @"Checking the new environment");
        if (ok && !FMLibrariesLoad(python) && FMLibrariesLoad([env stringByAppendingPathComponent:@"bin/python"])) {
            ok = NO;
            if (error) *error = [NSError errorWithDomain:@"FuzzyMacroLauncher" code:FMBrokenEnvironment userInfo:@{
                NSLocalizedDescriptionKey: @"The new Python environment doesn't work on this Mac, so the launcher kept the current one."}];
        }
        ok = ok && [self setUpRemote:python progress:progress error:error] && [self requireEnvironmentFree:error];
    }
    ok = ok && FMWriteConfig(fresh, env, runtime[@"id"], error);
    if (ok) progress(-1, @"Installing files");
    if (ok && replacing) ok = [fm moveItemAtPath:env toPath:replaced error:error];
    if (ok && ![fm moveItemAtPath:fresh toPath:env error:error]) {
        ok = NO;
        if (replacing) [fm moveItemAtPath:replaced toPath:env error:nil];
    }
    if (!ok) [fm removeItemAtPath:fresh error:nil];
    else [self finishReplacing];
    return ok;
}

- (BOOL)setUpRemote:(NSString *)python progress:(FMProgress)progress error:(NSError **)error {
    NSString *installer = [[NSBundle.mainBundle.resourcePath stringByAppendingPathComponent:@"remote"] stringByAppendingPathComponent:@"install.py"];
    progress(-1, @"Preparing Remote");
    if ([[NSFileManager defaultManager] fileExistsAtPath:installer] && FMRun(python, @[@"-s", installer], error)) return YES;
    if (error && !*error) *error = FMError(@"Remote setup failed. Check your internet connection and try Launch again.");
    return NO;
}

- (BOOL)environmentsPending {
    return ![[self settings][@"environmentsVersion"] isEqual:self.launcherVersion];
}

- (void)setEnvironmentsUpdated {
    NSMutableDictionary *settings = [self settings];
    settings[@"environmentsVersion"] = self.launcherVersion;
    [self saveSettings:settings];
}

// An id ends in a number that goes up with each build.
static NSString *FMRuntimeKind(NSString *runtime) {
    return [runtime stringByReplacingOccurrencesOfString:@"-\\d+$" withString:@"" options:NSRegularExpressionSearch
                                                   range:NSMakeRange(0, runtime.length)];
}

// Whether a version of Fuzzy Macro is one the add-on is for.
static BOOL FMNeedsAddon(NSDictionary *addon, NSString *version) {
    return FMCompareVersions(version, addon[@"through"]) != NSOrderedDescending
        && !(addon[@"from"] && FMCompareVersions(version, addon[@"from"]) == NSOrderedAscending);
}

- (BOOL)updateEnvironmentsChanged:(BOOL *)changed progress:(FMProgress)progress error:(NSError **)error {
    [self finishReplacing];
    if (!FMExists(self.environmentPath) && FMExists(self.replacedPath)) {
        if (error) *error = FMError([NSString stringWithFormat:@"The launcher couldn't put “%@” back. Rename it to fuzzy-macro-env.", self.replacedPath]);
        return NO;
    }
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *installed = [self installedRuntime];
    NSString *addonsPath = [self.root stringByAppendingPathComponent:@"addons"];
    NSMutableArray<NSString *> *folders = [NSMutableArray array];
    for (NSString *name in [fm contentsOfDirectoryAtPath:addonsPath error:nil]) {
        if (![name hasPrefix:@"."] && ![name hasSuffix:@".partial"]) [folders addObject:name];
    }
    if (!self.platform || (!installed && !folders.count)) return YES;

    progress(-1, @"Checking for updates");
    NSDictionary *manifest = [self manifestNewest:YES error:error];
    if (!manifest) return NO;
    NSDictionary *platform = manifest[@"platforms"][self.platform];
    if (![platform isKindOfClass:[NSDictionary class]]) return YES;
    NSDictionary *runtime = platform[@"runtime"];
    BOOL replace = installed && ![installed isEqualToString:runtime[@"id"]] && runtime[@"url"];
    // The add-ons with a newer build, by the name of the folder each replaces.
    NSMutableDictionary<NSString *, NSDictionary *> *newer = [NSMutableDictionary dictionary];
    for (NSString *name in folders) {
        for (NSDictionary *addon in platform[@"addons"]) {
            if ([addon[@"id"] isEqualToString:name]) {
                newer[name] = nil;
                break;
            }
            if (!newer[name] && [FMRuntimeKind(addon[@"id"]) isEqualToString:FMRuntimeKind(name)]) newer[name] = addon;
        }
    }
    if (!replace && !newer.count) return YES;

    NSArray<FMInstance *> *instances = [self instances];
    for (FMInstance *instance in instances) {
        if (![self.keepAlive isOnForFolder:instance.folder]) continue;
        if (error) *error = FMError([NSString stringWithFormat:@"Turn off Keep Running for “%@” before changing its files or repairing the "
                                     "shared environment.", instance.name]);
        return NO;
    }
    if (replace && ![self installEnvironment:runtime progress:progress error:error]) return NO;
    for (NSString *name in newer) {
        NSDictionary *addon = newer[name];
        NSString *folder = [addonsPath stringByAppendingPathComponent:addon[@"id"]];
        BOOL needed = NO;
        for (FMInstance *instance in instances) {
            NSString *version = instance.version;
            if (version && FMNeedsAddon(addon, version)) needed = YES;
        }
        // Launching downloads one that isn't needed yet.
        if (needed && addon[@"url"] && ![fm fileExistsAtPath:folder]
            && ![self fetch:addon into:folder message:@"Downloading libraries for older versions" progress:progress error:error]) return NO;
        if (![fm trashItemAtURL:[NSURL fileURLWithPath:[addonsPath stringByAppendingPathComponent:name]] resultingItemURL:nil error:error]) return NO;
    }
    *changed = YES;
    return YES;
}

- (NSString *)pythonFor:(FMInstance *)instance replaceEnvironment:(BOOL)replace addonPath:(NSString **)addonPath
               progress:(FMProgress)progress error:(NSError **)error {
    NSString *version = instance.version;
    if (!version) {
        if (error) *error = FMError(@"This instance's files are missing. Use Change Version to install them again.");
        return nil;
    }
    NSDictionary *manifest = [self manifest:error];
    if (!manifest) return nil;
    NSDictionary *platform = [self platformForVersion:version manifest:manifest];
    if (!platform) {
        if (error) *error = FMError([NSString stringWithFormat:@"Fuzzy Macro %@ can't run on this Mac. Use Change Version to pick another version.", version]);
        return nil;
    }
    NSString *notReady = [NSString stringWithFormat:@"Fuzzy Macro %@ isn't ready to download yet. Try again later.", version];
    NSString *broken = @"The Python environment in your home folder (fuzzy-macro-env) doesn't work. Repair replaces it.";

    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *python = [self.environmentPath stringByAppendingPathComponent:@"bin/python"];
    [self finishReplacing];
    if (replace || !FMExists(self.environmentPath)) {
        NSDictionary *runtime = platform[@"runtime"];
        if (!runtime[@"url"]) {
            if (error) *error = FMError(notReady);
            return nil;
        }
        if (![self installEnvironment:runtime progress:progress error:error]) return nil;
    } else if (![fm isExecutableFileAtPath:python]) {
        if (error) *error = FMError(broken);
        return nil;
    }

    if (![self setUpRemote:python progress:progress error:error]) return nil;

    // Older versions need extra libraries on PYTHONPATH. An environment set up for such a version can have
    // them already, which the module check finds.
    NSMutableArray *folders = [NSMutableArray array];
    for (NSDictionary *addon in platform[@"addons"]) {
        if (!FMNeedsAddon(addon, version)) continue;
        NSString *check = [NSString stringWithFormat:@"import importlib.util, sys; print('%%d.%%d' %% sys.version_info[:2], "
                           "importlib.util.find_spec('%@') is not None)", addon[@"module"] ?: @"easyocr"];
        NSString *found = FMOutput(python, @[@"-s", @"-c", check]);
        NSArray *parts = [[found stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]]
                          componentsSeparatedByString:@" "];
        if (parts.count != 2) {
            if (error) *error = FMError(broken);
            return nil;
        }
        if ([parts[1] isEqualToString:@"True"]) continue;
        if (!addon[@"url"]) {
            if (error) *error = FMError(notReady);
            return nil;
        }
        if (![parts[0] isEqualToString:addon[@"python"]]) {
            if (error) *error = FMError([NSString stringWithFormat:@"Fuzzy Macro %@ needs Python %@, and fuzzy-macro-env in your home "
                                         "folder has Python %@. Repair replaces it.", version, addon[@"python"], parts[0]]);
            return nil;
        }
        NSString *folder = [[self.root stringByAppendingPathComponent:@"addons"] stringByAppendingPathComponent:addon[@"id"]];
        if (replace) [fm removeItemAtPath:folder error:nil];
        if (![fm fileExistsAtPath:folder]
            && ![self fetch:addon into:folder message:@"Downloading libraries for older versions" progress:progress error:error]) {
            return nil;
        }
        [folders addObject:folder];
    }
    if (addonPath && folders.count) *addonPath = [folders componentsJoinedByString:@":"];
    return python;
}

// Downloads an archive listed in runtimes.json, checks it and unpacks it as folder.
- (BOOL)fetch:(NSDictionary *)entry into:(NSString *)folder message:(NSString *)message progress:(FMProgress)progress error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *archive = [[self.root stringByAppendingPathComponent:@"downloads"] stringByAppendingPathComponent:[entry[@"url"] lastPathComponent]];
    if (!FMDownloadFile(entry[@"url"], archive, message, progress, error)) return NO;
    progress(-1, @"Checking the download");
    unsigned long long size = [[fm attributesOfItemAtPath:archive error:nil] fileSize];
    if (size != [entry[@"size"] unsignedLongLongValue] || ![FMSHA256(archive) isEqualToString:entry[@"sha256"]]) {
        [fm removeItemAtPath:archive error:nil];
        if (error) *error = FMError(@"The download was damaged. Try again.");
        return NO;
    }

    // Unpack beside the final folder, so a stopped unpack never looks installed.
    progress(-1, @"Unpacking");
    NSString *partial = [folder stringByAppendingString:@".partial"];
    [fm removeItemAtPath:partial error:nil];
    [fm createDirectoryAtPath:partial withIntermediateDirectories:YES attributes:nil error:nil];
    NSString *listing = FMOutput(@"/usr/bin/tar", @[@"-tzf", archive]);
    BOOL namesSafe = listing != nil;
    for (NSString *line in [listing componentsSeparatedByCharactersInSet:[NSCharacterSet newlineCharacterSet]]) {
        if (line.length && !FMZipNameSafe(line)) namesSafe = NO;
    }
    if (!namesSafe) {
        [fm removeItemAtPath:archive error:nil];
        [fm removeItemAtPath:partial error:nil];
        if (error) *error = FMError(@"The download was damaged. Try again.");
        return NO;
    }
    BOOL ok = FMRun(@"/usr/bin/tar", @[@"-xzf", archive, @"-C", partial], error)
        && FMUnpackedTreeSafe(partial, error)
        && [fm moveItemAtPath:partial toPath:folder error:error];
    [fm removeItemAtPath:archive error:nil];
    if (!ok) [fm removeItemAtPath:partial error:nil];
    return ok;
}

@end
