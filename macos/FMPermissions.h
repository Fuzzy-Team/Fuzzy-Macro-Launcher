#import <Foundation/Foundation.h>

// Something macOS has to allow before Fuzzy Macro works. macOS asks the app that starts the macro, so
// these are the launcher's own permissions.
@interface FMPermission : NSObject
// What System Settings calls it on this macOS, so it can be found there.
@property (readonly) NSString *name;
// What Fuzzy Macro uses it for.
@property (readonly) NSString *detail;
// What to do in System Settings, shown until it's allowed.
@property (readonly) NSString *steps;
// Shown once it's allowed, for a part of the setting the launcher can't check.
@property (readonly) NSString *reminder;
// The macro refuses to start without it.
@property (readonly) BOOL required;
// Checked each time, since it changes in System Settings while the launcher runs.
@property (readonly) BOOL granted;
// Whether request shows macOS's own prompt. Otherwise it opens System Settings.
@property (readonly) BOOL prompts;
// Asks macOS when it still will, and otherwise opens System Settings where it can be switched on.
- (void)request;
@end

// The permissions this Mac has, in the order they're shown. Older macOS versions have fewer.
NSArray<FMPermission *> *FMPermissions(void);

// macOS 27 can stop Chrome from reading its own files when it's started through this app, unless the app
// has Google Chrome turned on under Files & Folders. Chrome then quits without a window and macOS shows
// no prompt. Reading the folder fails with "not permitted" while the switch is off.
// Only checked on a Mac that has Google Chrome; with another browser there is nothing to allow.
BOOL FMChromeBlocked(void);
// Whether this Mac has Google Chrome.
BOOL FMChromeInstalled(void);
