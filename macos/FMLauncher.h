#import <Foundation/Foundation.h>
#import "FMKeepAlive.h"

// fraction is 0-1, or below 0 while the amount of work is unknown.
typedef void (^FMProgress)(double fraction, NSString *message);

// A problem to show the user as is.
NSError *FMError(NSString *message);

@interface FMInstance : NSObject
@property (copy) NSString *folder;
@property (copy) NSString *name;
@property (readonly) NSString *path;
@property (readonly) NSString *macroPath;
@property (readonly) NSString *logPath;
// The folder of a Fuzzy Macro the user already had, for an instance added with Add Existing or found
// automatically. nil for instances the launcher installed itself. Removing such an instance leaves it alone.
@property (copy) NSString *externalPath;
// Whether the instance takes betas: the version picker lists them and updates offer them. Saved with -save.
@property BOOL beta;
// A daily run: start and stop times like 23:00, or nil when the instance has no schedule. Saved with -save.
@property (copy) NSString *scheduleStart;
@property (copy) NSString *scheduleStop;
// Whether a scheduled start installs the newest version first. Saved with -save.
@property BOOL scheduleUpdate;
// Read from the macro's files each time, since the macro can update itself. nil when missing.
- (NSString *)version;
// The short id of the commit the files came from, or nil. It's read from the macro's own record, which
// its window shows after the version and its updater writes and removes too.
- (NSString *)commit;
// Writes the name, folder and update channel to instance.json.
- (void)save;
// Whether the version has the Testing Library, which picks the channel and tests inside the macro.
@property (readonly) BOOL hasLibrary;
// Whether the macro's own updater manages the files. It keeps snapshots, so the launcher's installs stay out of its way.
@property (readonly) BOOL managed;
// Whether that updater has recorded anything yet. Until it has, there is nothing of its own to go back to.
@property (readonly) BOOL hasUpdateRecord;
// The script that turns tests off and restores, or its copy outside the files updates replace. nil when there's neither.
@property (readonly) NSString *recoverScript;
// The channel in the updater's record: stable, beta or nightly. nil when it hasn't one.
@property (readonly) NSString *channel;
// The revision codes of the tests that are on, like RED-AI-4.
@property (readonly) NSArray<NSString *> *enabledTests;
// The build in the updater's record, with commit, version and channel where they're known.
@property (readonly) NSDictionary<NSString *, NSString *> *build;
// Each time the macro runs, oldest first, from history.json in the instance's folder. A run has start and end
// as seconds since 1970, the version, why it started (you, schedule, restart, link, keepRunning) and how it ended (closed,
// schedule, error, exited). A run without an end is running now, or the launcher closed while it ran.
- (NSArray<NSDictionary *> *)runs;
- (void)beginRun:(NSString *)reason agentBirth:(unsigned long long)birth;
- (void)endRun:(NSString *)result;
@end

// A commit of the macro, as the version picker lists it.
@interface FMCommit : NSObject
@property (copy) NSString *sha;
@property (copy) NSString *summary;
// The day it was made, like 2026-12-12.
@property (copy) NSString *date;
@end

@interface FMRelease : NSObject
@property (copy) NSString *tag;
@property BOOL beta;
// The release's text on GitHub, which says what changed.
@property (copy) NSString *notes;
@end

// A newer version of the launcher itself.
@interface FMLauncherUpdate : NSObject
@property (copy) NSString *version;
@property (copy) NSString *url;
// The release's text on GitHub, or nil when it couldn't be read.
@property (copy) NSString *notes;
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
// existance, if given, collects the Existance Macro folders (bss-macro-py with e_macro.command) the walk
// passes that haven't been migrated or dismissed.
- (NSArray<NSString *> *)findInstallationsWithProgress:(FMProgress)progress existance:(NSMutableArray<NSString *> *)existance;
// Whether the folder is an Existance Macro, whatever it's called.
- (BOOL)isExistanceMacro:(NSString *)path;
// Copies the user's profiles, patterns and settings into the instance. Install a version into it
// afterwards, which keeps them, then copy the models. The Existance folder isn't changed.
- (BOOL)copyExistanceData:(NSString *)path into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error;
// Copies the user's AI models into the instance, over any the version installed.
- (BOOL)copyExistanceModels:(NSString *)path into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error;
// Stops suggesting the folder.
- (void)ignoreExistance:(NSString *)path;
// Makes instances of those folders, and remembers them so removing one keeps it gone.
- (NSArray<FMInstance *> *)adoptInstallations:(NSArray<NSString *> *)paths;
// An instance for a folder the user picked, or the one it already has. nil with error when it isn't Fuzzy Macro.
- (FMInstance *)addInstallationAt:(NSString *)path error:(NSError **)error;
- (BOOL)renameInstance:(FMInstance *)instance to:(NSString *)name error:(NSError **)error;
// Moves the instance to the Trash, after turning off Keep Running for it, so no job is left pointing at it.
- (BOOL)trashInstance:(FMInstance *)instance error:(NSError **)error;
- (NSMutableDictionary *)settings;
- (void)saveSettings:(NSDictionary *)settings;
// An on/off setting in launcher.json, and what it is before the user changes it.
- (BOOL)boolSetting:(NSString *)key fallback:(BOOL)fallback;
- (void)setBoolSetting:(NSString *)key to:(BOOL)on;
// Whether the macro with this process id has its window open. The window is a browser talking to the
// macro's local web server, so a connection to that server means it's open. This runs lsof, so call it
// off the main thread.
- (BOOL)macroWindowOpen:(pid_t)pid;
// Writes a zip for support to zipPath: the instance's current profile, its log and system info. It reads the
// files directly, so it works when the macro can't start. This runs tools, so call it off the main thread.
// usage, when given, is a CSV of the macro's CPU and memory use while it ran, saved as usage.csv.
- (BOOL)exportDebugFor:(FMInstance *)instance to:(NSString *)zipPath usage:(NSString *)usage error:(NSError **)error;

// The CPU (percent of one core) and memory (bytes) of the process and its children, as @"cpu" and @"memory".
// This runs ps, so call it off the main thread.
- (NSDictionary *)usageOfProcess:(pid_t)pid;

// Whether the launcher opens when the user logs in.
@property BOOL opensAtLogin;

// The launch agents that keep instances running at login and after a crash, one per instance.
@property (readonly) FMKeepAlive *keepAlive;

// A copy of the instance's macro, profiles and settings as a new instance. This copies files, so call it off
// the main thread.
- (FMInstance *)duplicateInstance:(FMInstance *)instance error:(NSError **)error;

// Installing another version keeps the files of the one it replaces, so the instance can go back to it.
// The version kept, like 1.4.0, or nil when there's none to go back to.
- (NSString *)previousVersionOf:(FMInstance *)instance;
// Puts the kept version back, keeping the current one in its place. The user's profiles and patterns stay.
- (BOOL)goBack:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error;

// Runs the macro's recovery script with action "disable" (turn all tests off) or "restore" (the last working
// version). It works when the macro can't open. The macro has to be closed.
- (BOOL)recover:(FMInstance *)instance action:(NSString *)action progress:(FMProgress)progress error:(NSError **)error;

// A zip of the instance's whole Fuzzy Macro folder, profiles and patterns included. Restoring one makes a
// new instance from it. These run tools, so call them off the main thread.
- (BOOL)backUp:(FMInstance *)instance to:(NSString *)zipPath error:(NSError **)error;
- (FMInstance *)restoreBackup:(NSString *)zipPath error:(NSError **)error;

// Profiles. Exporting zips all of the instance's profiles. Importing is in steps, since profiles with the
// same name are replaced: unpack a zip, ask which names it has, then import. These run tools, so call them
// off the main thread.
- (BOOL)exportProfilesFor:(FMInstance *)instance to:(NSString *)zipPath error:(NSError **)error;
// The folder the zip was unpacked into, or nil with error when it holds no profiles. Remove it when done.
- (NSString *)unpackProfiles:(NSString *)zipPath error:(NSError **)error;
- (NSArray<NSString *> *)profileNamesIn:(NSString *)unpacked;
- (BOOL)instance:(FMInstance *)instance hasProfileNamed:(NSString *)name;
// Adds the unpacked profiles to the instance. Profiles it already has move to the Trash first.
- (BOOL)importProfilesFrom:(NSString *)unpacked into:(FMInstance *)instance error:(NSError **)error;
// The names of the instance's profiles.
- (NSArray<NSString *> *)profileNamesFor:(FMInstance *)instance;
// How the instance shares a profile with the others: "both", "send" (its changes go out, others' don't come
// in) or "receive". nil when it doesn't share it. Pass nil to setSyncMode to stop sharing.
- (NSString *)syncModeOf:(NSString *)profile in:(FMInstance *)instance;
- (void)setSyncMode:(NSString *)mode ofProfile:(NSString *)profile in:(FMInstance *)instance;
// Moves the profile to the Trash and stops sharing it from this instance.
- (BOOL)deleteProfile:(NSString *)name from:(FMInstance *)instance error:(NSError **)error;
// Carries each shared profile's newest files to the instances that receive it, leaving out the instance in
// skipFolder, which is running. Returns how many profiles changed. An instance with the Testing Library only
// shares with ones on the same build, since another build can save profiles differently. heldBack is set to
// whether that kept any apart.
- (NSUInteger)syncProfilesSkipping:(NSString *)skipFolder heldBack:(BOOL *)heldBack;

// What's working and what isn't, for the instance: dictionaries with name, ok and detail. This runs tools,
// so call it off the main thread.
- (NSArray<NSDictionary *> *)healthCheckFor:(FMInstance *)instance;

// The launcher's own version, and a newer release of it when there is one. These use the network and block.
@property (readonly) NSString *launcherVersion;
- (FMLauncherUpdate *)launcherUpdate:(NSError **)error;
// Downloads the update and starts a script that swaps it in once this app has quit. The caller quits.
- (BOOL)installLauncherUpdate:(FMLauncherUpdate *)update progress:(FMProgress)progress error:(NSError **)error;

// These use the network and block, so call them off the main thread.
// Releases this Mac can run, newest first.
- (NSArray<FMRelease *> *)releases:(NSError **)error;
- (BOOL)installRelease:(NSString *)tag into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error;
// The macro's branches, main first.
- (NSArray<NSString *> *)branches:(NSError **)error;
// The newest commits on a branch, newest first.
- (NSArray<FMCommit *> *)commitsOnBranch:(NSString *)branch error:(NSError **)error;
// Installs the way installRelease does, from a commit. The instance remembers it for Repair.
- (BOOL)installCommit:(NSString *)sha into:(FMInstance *)instance progress:(FMProgress)progress error:(NSError **)error;
// Python from ~/fuzzy-macro-env, downloaded when there is none. replaceEnvironment moves the current
// one to the Trash first. addonPath is set when the version needs that folder on PYTHONPATH.
- (NSString *)pythonFor:(FMInstance *)instance replaceEnvironment:(BOOL)replace addonPath:(NSString **)addonPath
               progress:(FMProgress)progress error:(NSError **)error;
// Something known to stop a version of the macro from working on this Mac, from compat.json: title, message,
// name and health. nil when there's nothing. refreshWarnings fetches the newest list, which the launcher
// keeps for offline use. The app carries the list it was built with.
- (NSDictionary *)warningForVersion:(NSString *)version;
- (void)refreshWarnings;
// What to paste into a support message: versions, this Mac, the health check and the last runs.
- (NSString *)reportFor:(FMInstance *)instance checks:(NSArray<NSDictionary *> *)checks running:(BOOL)running;
@end

NSComparisonResult FMCompareVersions(NSString *a, NSString *b);

// A run as two lines: when it ran, and how it started and ended.
NSArray<NSString *> *FMRunLines(NSDictionary *run, BOOL runningNow);
