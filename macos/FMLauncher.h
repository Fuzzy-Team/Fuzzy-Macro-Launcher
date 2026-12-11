#import <Foundation/Foundation.h>

// fraction is 0-1, or below 0 while the amount of work is unknown.
typedef void (^FMProgress)(double fraction, NSString *message);

@interface FMInstance : NSObject
@property (copy) NSString *folder;
@property (copy) NSString *name;
@property (readonly) NSString *path;
@property (readonly) NSString *macroPath;
@property (readonly) NSString *logPath;
// The folder of a Fuzzy Macro the user already had, for an instance added with Add Existing or found
// automatically. nil for instances the launcher installed itself. Removing such an instance leaves it alone.
@property (copy) NSString *externalPath;
// Read from the macro's files each time, since the macro can update itself. nil when missing.
- (NSString *)version;
@end

@interface FMRelease : NSObject
@property (copy) NSString *tag;
@property BOOL beta;
@end

@interface FMLauncher : NSObject
@property (readonly) NSString *root;
// The runtimes.json key for this Mac, or nil with unsupportedReason set.
@property (readonly) NSString *platform;
@property (readonly) NSString *unsupportedReason;
// ~/fuzzy-macro-env, the Python environment every copy of Fuzzy Macro uses, run_macro.command too.
@property (readonly) NSString *environmentPath;

- (NSArray<FMInstance *> *)instances;
- (FMInstance *)createInstanceNamed:(NSString *)name error:(NSError **)error;
// Fuzzy Macro folders already on this Mac that aren't instances yet (and weren't removed earlier). This
// walks folders, so call it off the main thread. progress, if given, is told which folder it's in.
- (NSArray<NSString *> *)findInstallationsWithProgress:(FMProgress)progress;
// Makes instances of those folders, and remembers them so removing one keeps it gone.
- (NSArray<FMInstance *> *)adoptInstallations:(NSArray<NSString *> *)paths;
// An instance for a folder the user picked, or the one it already has. nil with error when it isn't Fuzzy Macro.
- (FMInstance *)addInstallationAt:(NSString *)path error:(NSError **)error;
- (BOOL)renameInstance:(FMInstance *)instance to:(NSString *)name error:(NSError **)error;
- (BOOL)trashInstance:(FMInstance *)instance error:(NSError **)error;
- (NSMutableDictionary *)settings;
- (void)saveSettings:(NSDictionary *)settings;
// Whether the macro with this process id has its window open. The window is a browser talking to the
// macro's local web server, so a connection to that server means it's open. This runs lsof, so call it
// off the main thread.
- (BOOL)macroWindowOpen:(pid_t)pid;
// Writes a zip for support to zipPath: the instance's current profile, its log and system info. It reads the
// files directly, so it works when the macro can't start. This runs tools, so call it off the main thread.
- (BOOL)exportDebugFor:(FMInstance *)instance to:(NSString *)zipPath error:(NSError **)error;

// These use the network and block, so call them off the main thread.
// Releases this Mac can run, newest first.
- (NSArray<FMRelease *> *)releases:(NSError **)error;
- (BOOL)installRelease:(NSString *)tag into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error;
// Python from ~/fuzzy-macro-env, downloaded when there is none. replaceEnvironment moves the current
// one to the Trash first. addonPath is set when the version needs that folder on PYTHONPATH.
- (NSString *)pythonFor:(FMInstance *)instance replaceEnvironment:(BOOL)replace addonPath:(NSString **)addonPath
               progress:(FMProgress)progress error:(NSError **)error;
@end

NSComparisonResult FMCompareVersions(NSString *a, NSString *b);
