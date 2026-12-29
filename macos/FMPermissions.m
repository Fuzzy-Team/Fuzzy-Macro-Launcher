#import "FMPermissions.h"
#import <Cocoa/Cocoa.h>
#import <ApplicationServices/ApplicationServices.h>
#import <IOKit/hidsystem/IOHIDLib.h>
#import <dlfcn.h>
#import <unistd.h>

// Whether this Mac has Google Chrome. The check below matters there, because Fuzzy Macro opens its window in
// Chrome when it is installed. A leftover Chrome folder on a Mac that runs another browser says nothing.
BOOL FMChromeInstalled(void) {
    NSURL *app = [[NSWorkspace sharedWorkspace] URLForApplicationWithBundleIdentifier:@"com.google.Chrome"];
    // LaunchServices can keep pointing at a copy that was deleted.
    return app != nil && [[NSFileManager defaultManager] fileExistsAtPath:app.path];
}

BOOL FMChromeBlocked(void) {
    if (!FMChromeInstalled()) return NO;
    NSString *folder = [NSHomeDirectory() stringByAppendingPathComponent:@"Library/Application Support/Google/Chrome"];
    NSFileManager *files = [NSFileManager defaultManager];
    if (![files fileExistsAtPath:folder]) return NO;
    NSError *error = nil;
    [files contentsOfDirectoryAtPath:folder error:&error];
    return error.code == NSFileReadNoPermissionError;
}

// Early Catalina releases don't have these functions, and linking them directly crashes at launch.
static BOOL FMScreenCaptureGranted(void) {
    static BOOL (*preflight)(void);
    static dispatch_once_t once;
    dispatch_once(&once, ^{ preflight = dlsym(RTLD_DEFAULT, "CGPreflightScreenCaptureAccess"); });
    if (preflight) return preflight();
    // Without the check, other apps' window names only show up once Screen Recording is allowed.
    BOOL granted = NO;
    CFArrayRef windows = CGWindowListCopyWindowInfo(kCGWindowListOptionOnScreenOnly, kCGNullWindowID);
    for (NSDictionary *window in (__bridge NSArray *)windows) {
        if ([window[(__bridge id)kCGWindowOwnerPID] intValue] == getpid()) continue;
        if (window[(__bridge id)kCGWindowName]) { granted = YES; break; }
    }
    if (windows) CFRelease(windows);
    return granted;
}

static void FMRequestScreenCapture(void) {
    BOOL (*request)(void) = dlsym(RTLD_DEFAULT, "CGRequestScreenCaptureAccess");
    if (request) request();
    else { CGImageRef image = CGWindowListCreateImage(CGRectMake(0, 0, 1, 1), kCGWindowListOptionOnScreenOnly, kCGNullWindowID, kCGWindowImageDefault); if (image) CGImageRelease(image); }
}

static void FMOpenPane(NSString *pane) {
    NSString *url = [@"x-apple.systempreferences:com.apple.preference.security" stringByAppendingString:pane ? [@"?" stringByAppendingString:pane] : @""];
    [[NSWorkspace sharedWorkspace] openURL:[NSURL URLWithString:url]];
}

static NSString *const FMTurnOn = @"In System Settings, turn on Fuzzy Macro Launcher.";

@implementation FMPermission {
    BOOL (^_check)(void);
    BOOL (^_prompts)(void);
    void (^_ask)(void);
}

- (instancetype)initWithName:(NSString *)name detail:(NSString *)detail steps:(NSString *)steps reminder:(NSString *)reminder
                    required:(BOOL)required check:(BOOL (^)(void))check prompts:(BOOL (^)(void))prompts ask:(void (^)(void))ask {
    if ((self = [super init])) {
        _name = name;
        _detail = detail;
        _steps = steps;
        _reminder = reminder;
        _required = required;
        _check = check;
        _prompts = prompts;
        _ask = ask;
    }
    return self;
}

- (BOOL)granted { return _check(); }
- (BOOL)prompts { return _prompts(); }
- (void)request { _ask(); }
@end

NSArray<FMPermission *> *FMPermissions(void) {
    NSMutableArray *list = [NSMutableArray array];
    NSOperatingSystemVersion os = [NSProcessInfo processInfo].operatingSystemVersion;
    // macOS 27 renamed Accessibility, and from 27.3 it's allowed under System & App Protection Override,
    // where the prompt can't give it. There the check passes once the launcher is added, even while it's
    // still set to Ask First, so the last step stays on screen.
    BOOL override = os.majorVersion > 27 || (os.majorVersion == 27 && os.minorVersion >= 3);
    NSString *name = override ? @"System & App Protection Override" : os.majorVersion == 27 ? @"Device Control and Data Access" : @"Accessibility";
    NSString *steps = override ? @"1. Scroll down and click System & App Protection Override.\n"
                                  "2. Click +, then choose Fuzzy Macro Launcher in Applications.\n"
                                  "3. Click Choose Apps, then click + and choose Roblox.\n"
                                  "4. Go back to Fuzzy Macro Launcher and change Ask First to Always."
                               : [FMTurnOn stringByAppendingString:@" If it isn't in the list, click + and add it from Applications."];
    NSString *reminder = override ? @"The launcher can't tell whether it's set to Always. If macOS keeps asking you to Allow Until "
                                     "Tomorrow, change Ask First to Always in System Settings." : nil;
    [list addObject:[[FMPermission alloc] initWithName:name detail:@"Lets Fuzzy Macro press keys and click in Roblox." steps:steps
                                              reminder:reminder required:YES
        check:^BOOL { return AXIsProcessTrusted(); }
        prompts:^BOOL { return !override; }
        ask:^{
            if (override) return FMOpenPane(nil);
            AXIsProcessTrustedWithOptions((__bridge CFDictionaryRef)@{(__bridge id)kAXTrustedCheckOptionPrompt: @YES});
        }]];

    // Screen Recording and Input Monitoring exist from macOS 10.15.
    if (@available(macOS 10.15, *)) {
        // macOS only asks once. After that the switch is in System Settings.
        NSString *asked = @"askedScreenRecording";
        [list addObject:[[FMPermission alloc] initWithName:os.majorVersion >= 15 ? @"Screen & System Audio Recording" : @"Screen Recording"
                                                    detail:@"Lets Fuzzy Macro see what's on screen." steps:FMTurnOn reminder:nil required:YES
            check:^BOOL { return FMScreenCaptureGranted(); }
            prompts:^BOOL { return ![[NSUserDefaults standardUserDefaults] boolForKey:asked]; }
            ask:^{
                NSUserDefaults *defaults = [NSUserDefaults standardUserDefaults];
                if ([defaults boolForKey:asked]) return FMOpenPane(@"Privacy_ScreenCapture");
                [defaults setBool:YES forKey:asked];
                FMRequestScreenCapture();
            }]];
        if (dlsym(RTLD_DEFAULT, "IOHIDCheckAccess") && dlsym(RTLD_DEFAULT, "IOHIDRequestAccess"))
        [list addObject:[[FMPermission alloc] initWithName:@"Input Monitoring" detail:@"Lets Fuzzy Macro hear its hotkeys while Roblox is in front."
                                                     steps:FMTurnOn reminder:nil required:NO
            check:^BOOL { return IOHIDCheckAccess(kIOHIDRequestTypeListenEvent) == kIOHIDAccessTypeGranted; }
            prompts:^BOOL { return IOHIDCheckAccess(kIOHIDRequestTypeListenEvent) == kIOHIDAccessTypeUnknown; }
            ask:^{
                if (IOHIDCheckAccess(kIOHIDRequestTypeListenEvent) == kIOHIDAccessTypeUnknown) IOHIDRequestAccess(kIOHIDRequestTypeListenEvent);
                else FMOpenPane(@"Privacy_ListenEvent");
            }]];
    }

    if (FMChromeInstalled() && [[NSFileManager defaultManager] fileExistsAtPath:[NSHomeDirectory() stringByAppendingPathComponent:@"Library/Application Support/Google/Chrome"]]) {
        [list addObject:[[FMPermission alloc] initWithName:os.majorVersion >= 27 ? @"Files & Folders" : @"Files and Folders"
                                                    detail:@"Lets Fuzzy Macro's window open in Google Chrome."
                                                     steps:@"In System Settings, find Fuzzy Macro Launcher and turn on Google Chrome under it." reminder:nil required:NO
            check:^BOOL { return !FMChromeBlocked(); }
            prompts:^BOOL { return NO; }
            ask:^{ FMOpenPane(@"Privacy_FilesAndFolders"); }]];
    }
    return list;
}
