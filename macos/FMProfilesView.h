#import <Cocoa/Cocoa.h>
#import "FMLauncher.h"

// The page for profiles: a row for each profile with a chip for each instance, which says whether that instance
// syncs the profile with the others. It covers the instance's side of the window while Profiles is
// chosen in the sidebar.
@interface FMProfilesView : NSView
@property (strong) FMLauncher *launcher;
// Back up or restore one instance's profiles.
@property (copy) void (^exportFrom)(FMInstance *instance);
@property (copy) void (^importInto)(FMInstance *instance);
// Asks to move the profile to the Trash. The caller reloads the page afterwards.
@property (copy) void (^deleteProfile)(NSString *name, FMInstance *instance);
// The folder of the instance whose macro is running, which syncing leaves alone.
@property (copy) NSString *(^runningFolder)(void);
// Locks the buttons while the launcher works.
@property (nonatomic) BOOL busy;
// A line under the profiles, for what just happened.
@property (nonatomic, copy) NSString *note;
// Reads the instances and their profiles again.
- (void)reload;
// Whether profiles sync when a macro launches and closes.
@property (readonly) BOOL syncsAutomatically;
@end
