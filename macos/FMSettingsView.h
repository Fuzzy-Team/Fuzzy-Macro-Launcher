#import <Cocoa/Cocoa.h>
#import "FMLauncher.h"

// The launcher's own settings: its version and updates, the menu bar status, opening at login, restarts,
// notifications, setup, and the folders it keeps.
// It covers the instance's side of the window while Settings is chosen in the sidebar.
@interface FMSettingsView : NSView
@property (readonly) FMLauncher *launcher;
- (instancetype)initWithLauncher:(FMLauncher *)launcher;
@property (copy) void (^checkForUpdates)(void);
@property (copy) void (^openSetup)(void);
// The menu bar status lives in the window controller, which these read and flip.
@property (copy) BOOL (^menuBarOn)(void);
@property (copy) void (^toggleMenuBar)(void);
// Locks the buttons while the launcher works.
@property (nonatomic) BOOL busy;
// Reads the launcher's settings again.
- (void)reload;
@end
