// Run by environment_test.sh, which makes the scratch home and serves the stand-in runtimes.
#import <Foundation/Foundation.h>
#import <CommonCrypto/CommonDigest.h>
#import <objc/runtime.h>
#import "../FMLauncher.h"

static int failures = 0;
static NSString *work, *server, *env;
static NSFileManager *fm;
static FMLauncher *launcher;

static void check(BOOL ok, NSString *what, NSString *detail) {
    printf("%s  %s%s\n", ok ? "ok  " : "FAIL", what.UTF8String, ok || !detail ? "" : [@": " stringByAppendingString:detail].UTF8String);
    if (!ok) failures++;
}

// The Trash, in the scratch folder.
@implementation NSFileManager (Test)
- (BOOL)test_trashItemAtURL:(NSURL *)url resultingItemURL:(NSURL **)result error:(NSError **)error {
    return [self moveItemAtPath:url.path toPath:[work stringByAppendingPathComponent:[@"trash/" stringByAppendingString:url.lastPathComponent]] error:error];
}
@end

static BOOL exists(NSString *path) { return [fm attributesOfItemAtPath:path error:nil] != nil; }
static BOOL trashed(NSString *name) { return exists([work stringByAppendingPathComponent:[@"trash/" stringByAppendingString:name]]); }
static NSString *addonPath(NSString *name) { return [launcher.root stringByAppendingPathComponent:[@"addons/" stringByAppendingString:name]]; }
static BOOL marked(void) { return exists([env stringByAppendingPathComponent:@"marker"]); }
static BOOL leftovers(void) {
    return exists([env stringByAppendingString:@".new"]) || exists([env stringByAppendingString:@".new.partial"]) || exists([env stringByAppendingString:@".replaced"]);
}

static NSDictionary *archive(NSString *runtime, NSString *name) {
    NSData *data = [NSData dataWithContentsOfFile:[work stringByAppendingFormat:@"/serve/%@.tar.gz", name]];
    unsigned char digest[CC_SHA256_DIGEST_LENGTH];
    CC_SHA256(data.bytes, (CC_LONG)data.length, digest);
    NSMutableString *sha = [NSMutableString string];
    for (int i = 0; i < CC_SHA256_DIGEST_LENGTH; i++) [sha appendFormat:@"%02x", digest[i]];
    return @{@"id": runtime, @"python": @"3.9", @"url": [NSString stringWithFormat:@"%@/%@.tar.gz", server, name], @"sha256": sha, @"size": @(data.length)};
}

static void publish(NSDictionary *runtime) {
    NSMutableDictionary *addon = [archive(@"test-legacy-2", @"good") mutableCopy];
    addon[@"through"] = @"1.4.0c";
    addon[@"module"] = @"flask";
    NSDictionary *manifest = @{@"platforms": @{launcher.platform: @{@"from": @"1.0.0a", @"runtime": runtime, @"addons": @[addon]}}};
    [[NSJSONSerialization dataWithJSONObject:manifest options:0 error:nil] writeToFile:[work stringByAppendingPathComponent:@"manifest.json"] atomically:YES];
}

// An environment as it was before a case, with a file in it to tell it from a new one. runtime nil leaves the line out.
static void install(NSString *home, NSString *runtime) {
    for (NSString *suffix in @[@"", @".new", @".new.partial", @".replaced"]) [fm removeItemAtPath:[env stringByAppendingString:suffix] error:nil];
    NSString *trash = [work stringByAppendingPathComponent:@"trash"];
    [fm removeItemAtPath:trash error:nil];
    [fm createDirectoryAtPath:trash withIntermediateDirectories:YES attributes:nil error:nil];
    [fm copyItemAtPath:[work stringByAppendingPathComponent:@"runtime"] toPath:env error:nil];
    NSString *config = [NSString stringWithFormat:@"home = %@\ninclude-system-site-packages = false\n", home];
    if (runtime) config = [config stringByAppendingFormat:@"runtime = %@\n", runtime];
    [config writeToFile:[env stringByAppendingPathComponent:@"pyvenv.cfg"] atomically:YES encoding:NSUTF8StringEncoding error:nil];
    [fm createFileAtPath:[env stringByAppendingPathComponent:@"marker"] contents:nil attributes:nil];
}

static BOOL update(BOOL *changed, NSError **error) {
    *changed = NO;
    *error = nil;
    return [launcher updateEnvironmentsChanged:changed progress:^(double fraction, NSString *message) {} error:error];
}

int main(int argc, const char *argv[]) {
    if (argc < 3) return sleep(60);
    @autoreleasepool {
        work = @(argv[1]);
        server = @(argv[2]);
        fm = [NSFileManager defaultManager];
        method_exchangeImplementations(class_getInstanceMethod([NSFileManager class], @selector(trashItemAtURL:resultingItemURL:error:)),
                                       class_getInstanceMethod([NSFileManager class], @selector(test_trashItemAtURL:resultingItemURL:error:)));
        launcher = [FMLauncher new];
        env = launcher.environmentPath;
        if (![env hasPrefix:work] || ![launcher.root hasPrefix:work]) {
            printf("The launcher isn't using the scratch home, so nothing was run.\n");
            return 1;
        }
        if (!launcher.platform) {
            printf("Skipped: %s\n", launcher.unsupportedReason.UTF8String);
            return 0;
        }
        NSString *own = [env stringByAppendingPathComponent:@"bin"];
        NSDictionary *newest = archive(@"test-3", @"good");
        NSError *error = nil;
        BOOL changed = NO;
        publish(newest);

        check(update(&changed, &error) && !changed && !exists(env), @"with nothing installed, nothing is downloaded", error.localizedDescription);

        install(own, nil);
        __block int released = 0;
        launcher.releaseEnvironment = ^{ released++; };
        check(update(&changed, &error) && changed && !marked(), @"an environment from before ids were noted is replaced", error.localizedDescription);
        NSString *config = [NSString stringWithContentsOfFile:[env stringByAppendingPathComponent:@"pyvenv.cfg"] encoding:NSUTF8StringEncoding error:nil];
        NSString *expected = [NSString stringWithFormat:@"home = %@\ninclude-system-site-packages = false\nruntime = test-3\n", own];
        check([config isEqualToString:expected], @"the new one notes its id and its final folder", config);
        check(trashed(@"fuzzy-macro-env.replaced/marker") && !leftovers(), @"the old one goes to the Trash", nil);
        check(released > 0, @"the Remote bridge is closed first", nil);
        [fm createFileAtPath:[env stringByAppendingPathComponent:@"marker"] contents:nil attributes:nil];
        check(update(&changed, &error) && !changed && marked(), @"one that's up to date is left alone", error.localizedDescription);

        install(@"/Library/Frameworks/Python.framework/Versions/3.9/bin", nil);
        check(update(&changed, &error) && !changed && marked(), @"one install_dependencies.command made is left alone", error.localizedDescription);
        install(own, @"test-2");
        NSString *elsewhere = [work stringByAppendingPathComponent:@"elsewhere"];
        [fm moveItemAtPath:env toPath:elsewhere error:nil];
        [fm createSymbolicLinkAtPath:env withDestinationPath:elsewhere error:nil];
        check(update(&changed, &error) && !changed && marked(), @"one the user linked from another folder is left alone", error.localizedDescription);

        install(own, @"test-2");
        [fm removeItemAtPath:[work stringByAppendingPathComponent:@"manifest.json"] error:nil];
        check(!update(&changed, &error) && error && marked() && !leftovers(), @"offline, the environment stays, and the kept list doesn't count", nil);
        NSMutableDictionary *bad = [newest mutableCopy];
        bad[@"sha256"] = @"0";
        publish(bad);
        check(!update(&changed, &error) && marked() && !leftovers(), @"after a damaged download, the environment stays", nil);
        bad = [newest mutableCopy];
        bad[@"url"] = [server stringByAppendingString:@"/missing.tar.gz"];
        publish(bad);
        check(!update(&changed, &error) && marked() && !leftovers(), @"after a failed download, the environment stays", nil);
        publish(archive(@"test-3", @"noremote"));
        check(!update(&changed, &error) && error.code != FMBrokenEnvironment && marked() && !leftovers(), @"when Remote can't be set up, the environment stays", nil);
        publish(archive(@"test-3", @"broken"));
        check(!update(&changed, &error) && error.code == FMBrokenEnvironment && marked() && !leftovers(), @"when the new one doesn't work, the environment stays", nil);
        publish(newest);

        // A program running from the environment, like a macro run_macro.command started. macOS ends copies of its
        // own tools, so it's a copy of this one.
        NSString *program = [env stringByAppendingPathComponent:@"bin/sleep"];
        [fm copyItemAtPath:@(argv[0]) toPath:program error:nil];
        NSTask *task = [NSTask new];
        task.launchPath = program;
        [task launch];
        check(!update(&changed, &error) && marked() && [error.localizedDescription containsString:@"in use"], @"while something runs from it, the environment stays", error.localizedDescription);
        [task terminate];
        [task waitUntilExit];

        FMInstance *instance = [launcher createInstanceNamed:@"Test" error:nil];
        NSString *webapp = [instance.macroPath stringByAppendingPathComponent:@"src/webapp"];
        NSString *(^setVersion)(NSString *) = ^NSString *(NSString *version) {
            [fm createDirectoryAtPath:webapp withIntermediateDirectories:YES attributes:nil error:nil];
            [version writeToFile:[webapp stringByAppendingPathComponent:@"version.txt"] atomically:YES encoding:NSUTF8StringEncoding error:nil];
            return instance.version;
        };
        setVersion(@"1.4.0");
        NSString *plist = [FMKeepAlive plistPathForFolder:instance.folder home:NSHomeDirectory()];
        [fm createDirectoryAtPath:plist.stringByDeletingLastPathComponent withIntermediateDirectories:YES attributes:nil error:nil];
        [fm createFileAtPath:plist contents:nil attributes:nil];
        check(!update(&changed, &error) && marked() && [error.localizedDescription containsString:@"Keep Running"], @"with Keep Running on, the environment stays", error.localizedDescription);
        [fm removeItemAtPath:plist error:nil];

        install(own, @"test-3");
        [fm createDirectoryAtPath:addonPath(@"test-legacy-1") withIntermediateDirectories:YES attributes:nil error:nil];
        [fm createDirectoryAtPath:addonPath(@"other-1") withIntermediateDirectories:YES attributes:nil error:nil];
        check(update(&changed, &error) && changed && marked() && trashed(@"test-legacy-1") && !exists(addonPath(@"test-legacy-2")),
              @"an old add-on no instance needs is removed without a download", error.localizedDescription);
        check(exists(addonPath(@"other-1")), @"an add-on with no newer build stays", nil);
        install(own, @"test-3");
        setVersion(@"1.3.9");
        [fm createDirectoryAtPath:addonPath(@"test-legacy-1") withIntermediateDirectories:YES attributes:nil error:nil];
        check(update(&changed, &error) && changed && trashed(@"test-legacy-1") && exists(addonPath(@"test-legacy-2")), @"an old add-on an instance needs is replaced", error.localizedDescription);

        // Cut off between moving the old one away and the new one in, then just after.
        setVersion(@"1.4.1");
        install(own, @"test-3");
        [fm moveItemAtPath:env toPath:[env stringByAppendingString:@".replaced"] error:nil];
        check(update(&changed, &error) && marked() && !leftovers(), @"a replacement cut off halfway is undone", error.localizedDescription);
        [fm copyItemAtPath:env toPath:[env stringByAppendingString:@".replaced"] error:nil];
        check(update(&changed, &error) && marked() && !leftovers() && trashed(@"fuzzy-macro-env.replaced"), @"one cut off at the end is finished", error.localizedDescription);

        [fm moveItemAtPath:env toPath:[env stringByAppendingString:@".replaced"] error:nil];
        NSString *parent = env.stringByDeletingLastPathComponent;
        [fm setAttributes:@{NSFilePosixPermissions: @0555} ofItemAtPath:parent error:nil];
        BOOL finished = update(&changed, &error);
        [fm setAttributes:@{NSFilePosixPermissions: @0755} ofItemAtPath:parent error:nil];
        check(!finished && error, @"one that can't be put back isn't counted as done", nil);

        // Repair Environment, and the first launch.
        FMProgress quiet = ^(double fraction, NSString *message) {};
        install(@"/usr/bin", nil);
        publish(bad);
        check(![launcher pythonFor:instance replaceEnvironment:YES addonPath:NULL progress:quiet error:&error] && marked(), @"a repair that can't download keeps the environment", nil);
        publish(archive(@"test-3", @"broken"));
        check(![launcher pythonFor:instance replaceEnvironment:YES addonPath:NULL progress:quiet error:&error] && marked() && !leftovers(), @"a repair keeps an environment that works over one that doesn't", nil);
        [fm createFileAtPath:[env stringByAppendingPathComponent:@"broken"] contents:nil attributes:nil];
        check([launcher pythonFor:instance replaceEnvironment:YES addonPath:NULL progress:quiet error:&error] && !marked(), @"but replaces one that doesn't work either", error.localizedDescription);
        install(@"/usr/bin", nil);
        publish(newest);
        error = nil;
        check([launcher pythonFor:instance replaceEnvironment:NO addonPath:NULL progress:quiet error:&error] && marked(), @"launching doesn't replace the environment", error.localizedDescription);
        check([launcher pythonFor:instance replaceEnvironment:YES addonPath:NULL progress:quiet error:&error] && !marked() && trashed(@"fuzzy-macro-env.replaced/marker"),
              @"a repair replaces any environment", error.localizedDescription);
        [fm removeItemAtPath:env error:nil];
        check([launcher pythonFor:instance replaceEnvironment:NO addonPath:NULL progress:quiet error:&error] && exists(env), @"the first launch installs one", error.localizedDescription);
        check(update(&changed, &error) && !changed, @"which is then up to date", error.localizedDescription);

        check(launcher.environmentsPending, @"a new launcher version looks for updates", nil);
        [launcher setEnvironmentsUpdated];
        check(!launcher.environmentsPending, @"and only until it's done", nil);

        printf("%s: %d failure%s\n", failures ? "FAILED" : "PASSED", failures, failures == 1 ? "" : "s");
        return failures ? 1 : 0;
    }
}
