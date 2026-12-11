#import "FMPermissions.h"
#import <Cocoa/Cocoa.h>
#import <ApplicationServices/ApplicationServices.h>
#import <IOKit/hidsystem/IOHIDLib.h>

BOOL FMChromeBlocked(void) {
    NSString *folder = [NSHomeDirectory() stringByAppendingPathComponent:@"Library/Application Support/Google/Chrome"];
    NSFileManager *files = [NSFileManager defaultManager];
    if (![files fileExistsAtPath:folder]) return NO;
    NSError *error = nil;
    [files contentsOfDirectoryAtPath:folder error:&error];
    return error.code == NSFileReadNoPermissionError;
}

static void FMOpenPane(NSString *pane) {
    NSString *url = [@"x-apple.systempreferences:com.apple.preference.security" stringByAppendingString:pane ? [@"?" stringByAppendingString:pane] : @""];
    [[NSWorkspace sharedWorkspace] openURL:[NSURL URLWithString:url]];
}

@implementation FMPermission {
    BOOL (^_check)(void);
    void (^_ask)(void);
}

- (instancetype)initWithName:(NSString *)name detail:(NSString *)detail required:(BOOL)required
                       check:(BOOL (^)(void))check ask:(void (^)(void))ask {
    if ((self = [super init])) {
        _name = name;
        _detail = detail;
        _required = required;
        _check = check;
        _ask = ask;
    }
    return self;
}

- (BOOL)granted { return _check(); }
- (void)request { _ask(); }
@end

NSArray<FMPermission *> *FMPermissions(void) {
    NSMutableArray *list = [NSMutableArray array];
    NSOperatingSystemVersion os = [NSProcessInfo processInfo].operatingSystemVersion;
    // macOS 27 renamed Accessibility, and from 27.3 it's allowed under System & App Protection Override.
    BOOL override = os.majorVersion > 27 || (os.majorVersion == 27 && os.minorVersion >= 3);
    NSString *keys = @"Lets Fuzzy Macro send key presses.";
    if (override) keys = [keys stringByAppendingString:@" Allow it under System & App Protection Override, then add Roblox.app set to At Any Time."];
    else if (os.majorVersion == 27) keys = [keys stringByAppendingString:@" Called Device Control and Data Access on this macOS."];

    [list addObject:[[FMPermission alloc] initWithName:@"Accessibility" detail:keys required:YES
        check:^BOOL { return AXIsProcessTrusted(); }
        ask:^{
            // From 27.3 the prompt can't give it, so go straight to System Settings.
            if (override) return FMOpenPane(nil);
            AXIsProcessTrustedWithOptions((__bridge CFDictionaryRef)@{(__bridge id)kAXTrustedCheckOptionPrompt: @YES});
        }]];

    // Screen Recording and Input Monitoring exist from macOS 10.15.
    if (@available(macOS 10.15, *)) {
        [list addObject:[[FMPermission alloc] initWithName:@"Screen Recording" detail:@"Lets Fuzzy Macro read the screen." required:YES
            check:^BOOL { return CGPreflightScreenCaptureAccess(); }
            ask:^{
                // macOS only asks once. After that the switch is in System Settings.
                NSUserDefaults *defaults = [NSUserDefaults standardUserDefaults];
                if ([defaults boolForKey:@"askedScreenRecording"]) return FMOpenPane(@"Privacy_ScreenCapture");
                [defaults setBool:YES forKey:@"askedScreenRecording"];
                CGRequestScreenCaptureAccess();
            }]];
        [list addObject:[[FMPermission alloc] initWithName:@"Input Monitoring" detail:@"Lets Fuzzy Macro detect key presses, like its hotkeys." required:NO
            check:^BOOL { return IOHIDCheckAccess(kIOHIDRequestTypeListenEvent) == kIOHIDAccessTypeGranted; }
            ask:^{
                if (IOHIDCheckAccess(kIOHIDRequestTypeListenEvent) == kIOHIDAccessTypeUnknown) IOHIDRequestAccess(kIOHIDRequestTypeListenEvent);
                else FMOpenPane(@"Privacy_ListenEvent");
            }]];
    }

    if ([[NSFileManager defaultManager] fileExistsAtPath:[NSHomeDirectory() stringByAppendingPathComponent:@"Library/Application Support/Google/Chrome"]]) {
        [list addObject:[[FMPermission alloc] initWithName:@"Google Chrome Files" detail:@"Lets Fuzzy Macro's window open in Google Chrome." required:NO
            check:^BOOL { return !FMChromeBlocked(); }
            ask:^{ FMOpenPane(@"Privacy_FilesAndFolders"); }]];
    }
    return list;
}
