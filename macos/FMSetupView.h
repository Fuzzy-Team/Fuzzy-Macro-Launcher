#import <Cocoa/Cocoa.h>

// The page that gets the launcher ready: the permissions macOS has to allow, and a look for Fuzzy Macros
// already on this Mac. It covers the instance's side of the window while it shows.
@interface FMSetupView : NSView
@property (copy) void (^done)(void);
// Whether every required permission is allowed.
@property (readonly) BOOL ready;
// Reads the permissions again. They change in System Settings while the launcher runs.
- (void)refreshPermissions;
// Shows the search for Fuzzy Macros. fraction is 0-1.
- (void)scanProgress:(double)fraction message:(NSString *)message;
- (void)scanFinished:(NSString *)message;
@end
