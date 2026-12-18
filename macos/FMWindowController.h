#import <Cocoa/Cocoa.h>

@interface FMWindowController : NSWindowController
// Asks before quitting while the macro runs. NO cancels the quit.
- (BOOL)shouldQuit;
- (BOOL)stayOpen;
// Launch and Close for each instance, for the Dock's menu.
- (NSMenu *)dockMenu;
// Acts on a fuzzylauncher:// link: launch, start or close.
- (void)openLink:(NSURL *)url;
@end
