#import <Cocoa/Cocoa.h>

@interface FMWindowController : NSWindowController
// Asks before quitting while the macro runs. NO cancels the quit.
- (BOOL)shouldQuit;
@end
