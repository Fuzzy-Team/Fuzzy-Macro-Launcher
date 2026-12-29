#import <Foundation/Foundation.h>

// A launch agent, macOS's own scheduler entry for the user, for one instance. It starts the macro when the
// user logs in and again within a minute after it exits with an error. A normal close, such as Discord's
// /close, exits 0 and is not undone. Each instance has its own job, named after its folder, so two can be
// kept running at once. Whether it's on is whether the job's file exists in ~/Library/LaunchAgents.
@interface FMKeepAlive : NSObject
@property (readonly) NSString *home;
// The launchctl to run. /bin/launchctl, unless a test hands in a stand-in.
@property (readonly) NSString *launchctl;
- (instancetype)initWithHome:(NSString *)home launchctl:(NSString *)launchctl;

// The job's name, from the instance's folder name.
+ (NSString *)nameForFolder:(NSString *)folder;
+ (NSString *)labelForFolder:(NSString *)folder;
// Where the agent's file goes, in ~/Library/LaunchAgents.
+ (NSString *)plistPathForFolder:(NSString *)folder home:(NSString *)home;
// Where the starts and their output are logged, in ~/Library/Logs/FuzzyMacro.
+ (NSString *)logPathForFolder:(NSString *)folder home:(NSString *)home;
// What the agent's file holds for the macro in macroPath.
+ (NSDictionary *)jobForFolder:(NSString *)folder macroPath:(NSString *)macroPath home:(NSString *)home;

- (NSDictionary<NSString *, NSNumber *> *)runningJobs;
- (BOOL)unloadFolder:(NSString *)folder error:(NSError **)error;
- (BOOL)isOnForFolder:(NSString *)folder;
// Writes the agent's file, then unloads the job that was there and loads the new one, which starts the macro.
// When the file can't be written nothing else changes. When launchd won't load it, the file is removed again.
- (BOOL)turnOnForFolder:(NSString *)folder macroPath:(NSString *)macroPath error:(NSError **)error;
// Unloads the job, which ends the macro it started, and removes its file.
- (BOOL)turnOffForFolder:(NSString *)folder error:(NSError **)error;
@end
