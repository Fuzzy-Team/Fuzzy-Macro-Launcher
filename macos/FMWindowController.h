#import <Cocoa/Cocoa.h>

@interface FMWindowController : NSWindowController
// Asks before quitting while the macro runs. NO cancels the quit.
- (BOOL)shouldQuit;
- (BOOL)stayOpen;
// Leaves only the menu bar item: no Dock icon, no window. For a login start that stays in the background.
- (void)runInMenuBar;
// Launch and Close for each instance, for the Dock's menu.
- (NSMenu *)dockMenu;
// Acts on a fuzzylauncher:// link: launch, start or close.
- (void)openLink:(NSURL *)url;
@end
