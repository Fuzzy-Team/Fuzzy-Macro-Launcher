#import "FMKeepAlive.h"
#import "FMLauncher.h"
#include <CommonCrypto/CommonDigest.h>
#include <unistd.h>

static NSString *const FMKeepAlivePrefix = @"com.fuzzymacro.keepalive.";
// launchd's own PATH leaves out the folders where Homebrew keeps the Python versions run_macro.command falls
// back to when the virtual environment is unusable.
static NSString *const FMKeepAlivePath = @"/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin:/usr/sbin:/sbin";
// How long launchd waits before starting the job again, whatever made it exit.
static const NSInteger FMKeepAliveThrottle = 60;
// How long a job's name may be when it is the folder's name as it is, so its file in ~/Library/LaunchAgents stays
// well under the file system's 255 characters and the Windows launcher's task name, built the same way, under
// Task Scheduler's 238, however long the folder's name is. A longer one is shortened to one character more than
// this, a length no name kept as it is has.
static const NSUInteger FMKeepAliveNameLimit = 60;
// The digest's length in hex digits: 8, so two long names share one only by a chance of about 1 in 4 billion.
static const NSUInteger FMKeepAliveDigestDigits = 8;

@interface FMKeepAlive ()
// The job's name as launchctl is told it: the user's session domain and the label.
+ (NSString *)domain;
+ (NSString *)targetForFolder:(NSString *)folder;
@end

@implementation FMKeepAlive

- (instancetype)initWithHome:(NSString *)home launchctl:(NSString *)launchctl {
    if ((self = [super init])) {
        _home = [home copy];
        _launchctl = [launchctl copy];
    }
    return self;
}

// The label ends a domain path, gui/<uid>/<label>, so it can't hold a slash, and launchd lists it, so it keeps
// to letters, digits, "-" and ".". Every other byte of the folder's name is written as "_" and two hex digits,
// and "_" itself is written that way too, so each folder has one name and each name comes from one folder. The
// same rule as the Windows launcher's, so both name a folder alike. The log file's name comes from it as well.
+ (NSString *)nameForFolder:(NSString *)folder {
    static NSCharacterSet *plain;
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        plain = [NSCharacterSet characterSetWithCharactersInString:@"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.-"];
    });
    NSString *encoded = folder;
    if ([folder rangeOfCharacterFromSet:plain.invertedSet].location != NSNotFound) {
        const char *bytes = folder.UTF8String;
        NSMutableString *escaped = [NSMutableString string];
        for (NSUInteger i = 0; bytes[i]; i++) {
            unsigned char byte = (unsigned char)bytes[i];
            if ([plain characterIsMember:byte]) [escaped appendFormat:@"%C", (unichar)byte];
            else [escaped appendFormat:@"_%02x", byte];
        }
        encoded = escaped;
    }
    if (encoded.length <= FMKeepAliveNameLimit) return encoded;
    // The digest is of the folder's name, not of its start that is kept, so two long names that differ only at
    // the end still get their own. The name is FMKeepAliveNameLimit + 1 characters, longer than any name kept as
    // it is, so a folder named exactly like it is shortened in turn and the two don't share a job.
    const char *bytes = folder.UTF8String;
    unsigned char digest[CC_SHA256_DIGEST_LENGTH];
    CC_SHA256(bytes, (CC_LONG)strlen(bytes), digest);
    NSMutableString *name = [[encoded substringToIndex:FMKeepAliveNameLimit - FMKeepAliveDigestDigits] mutableCopy];
    [name appendString:@"-"];
    for (NSUInteger i = 0; i < FMKeepAliveDigestDigits / 2; i++) [name appendFormat:@"%02x", digest[i]];
    return name;
}

+ (NSString *)labelForFolder:(NSString *)folder {
    return [FMKeepAlivePrefix stringByAppendingString:[self nameForFolder:folder]];
}

+ (NSString *)plistPathForFolder:(NSString *)folder home:(NSString *)home {
    return [[home stringByAppendingPathComponent:@"Library/LaunchAgents"] stringByAppendingPathComponent:[[self labelForFolder:folder] stringByAppendingPathExtension:@"plist"]];
}

+ (NSString *)logPathForFolder:(NSString *)folder home:(NSString *)home {
    return [[home stringByAppendingPathComponent:@"Library/Logs/FuzzyMacro"]
            stringByAppendingPathComponent:[NSString stringWithFormat:@"keepalive-%@.log", [self nameForFolder:folder]]];
}

+ (NSDictionary *)jobForFolder:(NSString *)folder macroPath:(NSString *)macroPath home:(NSString *)home {
    NSString *log = [self logPathForFolder:folder home:home];
    return @{@"Label": [self labelForFolder:folder],
             // The script the user would double-click, by absolute path, so launchd finds it from any folder.
             @"ProgramArguments": @[@"/bin/bash", [macroPath stringByAppendingPathComponent:@"run_macro.command"]],
             @"EnvironmentVariables": @{@"PATH": FMKeepAlivePath},
             @"RunAtLoad": @YES,
             // Only a non-zero exit, a crash, starts the macro again. A normal quit leaves it closed.
             @"KeepAlive": @{@"SuccessfulExit": @NO},
             @"ThrottleInterval": @(FMKeepAliveThrottle),
             @"StandardOutPath": log,
             @"StandardErrorPath": log};
}

+ (NSString *)domain {
    return [NSString stringWithFormat:@"gui/%u", (unsigned)getuid()];
}

+ (NSString *)targetForFolder:(NSString *)folder {
    return [[self domain] stringByAppendingPathComponent:[self labelForFolder:folder]];
}

- (BOOL)isOnForFolder:(NSString *)folder {
    return [[NSFileManager defaultManager] fileExistsAtPath:[[self class] plistPathForFolder:folder home:_home]];
}

// Whether launchctl took the command. complaint gets what launchd said when it didn't.
- (BOOL)run:(NSArray<NSString *> *)arguments complaint:(NSString **)complaint {
    NSTask *task = [NSTask new];
    task.launchPath = _launchctl;
    task.arguments = arguments;
    NSPipe *pipe = [NSPipe pipe];
    task.standardError = pipe;
    task.standardOutput = pipe;
    @try {
        [task launch];
    } @catch (NSException *exception) {
        if (complaint) *complaint = exception.reason;
        return NO;
    }
    NSString *text = [[[NSString alloc] initWithData:[pipe.fileHandleForReading readDataToEndOfFile] encoding:NSUTF8StringEncoding]
                      stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]];
    [task waitUntilExit];
    if (complaint) *complaint = text;
    return task.terminationStatus == 0;
}

// launchctl list has one tab-separated row per loaded job. A dash in the PID column means idle.
- (NSDictionary<NSString *, NSNumber *> *)runningJobs {
    NSString *output = nil;
    if (![self run:@[@"list"] complaint:&output] || ![output hasPrefix:@"PID\tStatus\tLabel"]) return nil;
    NSMutableDictionary *jobs = [NSMutableDictionary dictionary];
    for (NSString *line in [output componentsSeparatedByString:@"\n"]) {
        NSArray<NSString *> *fields = [line componentsSeparatedByString:@"\t"];
        if (fields.count == 3 && [fields[2] hasPrefix:FMKeepAlivePrefix]) jobs[fields[2]] = @(fields[0].intValue);
    }
    return jobs;
}

- (BOOL)unloadFolder:(NSString *)folder error:(NSError **)error {
    NSString *complaint = nil;
    if ([self run:@[@"bootout", [[self class] targetForFolder:folder]] complaint:&complaint]) return YES;
    NSDictionary *jobs = [self runningJobs];
    if (jobs && !jobs[[[self class] labelForFolder:folder]]) return YES;
    if (error) *error = FMError([NSString stringWithFormat:@"Could not unload the Keep Running job for %@. %@", folder, complaint ?: @""]);
    return NO;
}

- (BOOL)turnOnForFolder:(NSString *)folder macroPath:(NSString *)macroPath error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    NSString *plist = [[self class] plistPathForFolder:folder home:_home];
    NSString *log = [[self class] logPathForFolder:folder home:_home];
    if (![fm fileExistsAtPath:[macroPath stringByAppendingPathComponent:@"run_macro.command"]]) {
        if (error) *error = FMError(@"This instance has no Fuzzy Macro installed yet. Install one before keeping it running.");
        return NO;
    }
    BOOL existed = [fm fileExistsAtPath:plist];
    // The file is written before launchd is told anything, so one that can't be written leaves the job as it was.
    NSData *file = [NSPropertyListSerialization dataWithPropertyList:[[self class] jobForFolder:folder macroPath:macroPath home:_home]
                                                           format:NSPropertyListXMLFormat_v1_0 options:0 error:error];
    BOOL written = file && [fm createDirectoryAtPath:plist.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:error]
        && [fm createDirectoryAtPath:log.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:error]
        && [file writeToFile:plist options:NSDataWritingAtomic error:error];
    if (!written) {
        // The reason comes from the file system, so it says which folder or file is in the way.
        if (error && *error) *error = FMError([NSString stringWithFormat:@"Could not write the launch agent %@: %@",
                                               plist.stringByAbbreviatingWithTildeInPath, (*error).localizedDescription]);
        return NO;
    }
    // Loading a job that is already loaded fails, so an earlier copy goes first. That stops the macro the job
    // started, which then starts again with the new file.
    [self run:@[@"bootout", [[self class] targetForFolder:folder]] complaint:NULL];
    NSString *complaint = nil;
    if ([self run:@[@"bootstrap", [[self class] domain], plist] complaint:&complaint]) return YES;
    // With no job on before, a file launchd wouldn't load is removed again, or the switch would show on.
    if (!existed) [fm removeItemAtPath:plist error:nil];
    if (error) {
        *error = FMError([NSString stringWithFormat:@"launchd could not load %@.%@", plist.stringByAbbreviatingWithTildeInPath,
                          complaint.length ? [@" " stringByAppendingString:complaint] : @""]);
    }
    return NO;
}

- (BOOL)turnOffForFolder:(NSString *)folder error:(NSError **)error {
    NSFileManager *fm = [NSFileManager defaultManager];
    // A job launchd has booted out is never restarted, so unloading it also ends the macro it started.
    if (![self unloadFolder:folder error:error]) return NO;
    NSString *plist = [[self class] plistPathForFolder:folder home:_home];
    return ![fm fileExistsAtPath:plist] || [fm removeItemAtPath:plist error:error];
}
@end
