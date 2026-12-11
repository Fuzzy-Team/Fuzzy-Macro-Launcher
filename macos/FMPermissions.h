#import <Foundation/Foundation.h>

// Something macOS has to allow before Fuzzy Macro works. macOS asks the app that starts the macro, so
// these are the launcher's own permissions.
@interface FMPermission : NSObject
@property (readonly) NSString *name;
// What Fuzzy Macro uses it for.
@property (readonly) NSString *detail;
// The macro refuses to start without it.
@property (readonly) BOOL required;
// Checked each time, since it changes in System Settings while the launcher runs.
@property (readonly) BOOL granted;
// Asks macOS when it still will, and otherwise opens System Settings where it can be switched on.
- (void)request;
@end

// The permissions this Mac has, in the order they're shown. Older macOS versions have fewer.
NSArray<FMPermission *> *FMPermissions(void);

// macOS 27 can stop Chrome from reading its own files when it's started through this app, unless the app
// has Google Chrome turned on under Files & Folders. Chrome then quits without a window and macOS shows
// no prompt. Reading the folder fails with "not permitted" while the switch is off.
BOOL FMChromeBlocked(void);
