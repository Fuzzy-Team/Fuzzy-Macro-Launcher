// Checks FMKeepAlive against a stand-in launchctl, so the real launchd and ~/Library/LaunchAgents are never touched.
// keepalive_harness <launchctl> <work folder>, with HOME inside the work folder. Prints one line per check.
#import <Foundation/Foundation.h>
#import "../FMKeepAlive.h"
#include <stdlib.h>
#include <unistd.h>

static int failures = 0;

static void check(BOOL ok, NSString *name, NSString *detail) {
    printf("%s %s%s%s\n", ok ? "ok" : "FAIL", name.UTF8String, ok || !detail ? "" : ": ", ok || !detail ? "" : detail.UTF8String);
    if (!ok) failures++;
}

// The same error the launcher shows, from FMLauncher.m, which isn't linked here.
NSError *FMError(NSString *message) {
    return [NSError errorWithDomain:@"FuzzyMacroLauncher" code:1 userInfo:@{NSLocalizedDescriptionKey: message}];
}

static NSString *calls(NSString *work) {
    return [NSString stringWithContentsOfFile:[work stringByAppendingPathComponent:@"calls.log"] encoding:NSUTF8StringEncoding error:nil] ?: @"";
}

static NSString *repeat(NSString *part, NSUInteger times) {
    return [@"" stringByPaddingToLength:part.length * times withString:part startingAtIndex:0];
}

static void clearCalls(NSString *work) {
    [[NSString stringWithFormat:@""] writeToFile:[work stringByAppendingPathComponent:@"calls.log"] atomically:YES encoding:NSUTF8StringEncoding error:nil];
}

int main(int argc, const char *argv[]) {
    @autoreleasepool {
        if (argc != 3) return fprintf(stderr, "usage: keepalive_harness <launchctl> <work folder>\n"), 2;
        NSString *launchctl = [NSString stringWithUTF8String:argv[1]], *work = [NSString stringWithUTF8String:argv[2]];
        NSString *home = [work stringByAppendingPathComponent:@"home"];
        NSString *uid = [NSString stringWithFormat:@"%u", (unsigned)getuid()];
        FMKeepAlive *keep = [[FMKeepAlive alloc] initWithHome:home launchctl:launchctl];
        NSFileManager *fm = [NSFileManager defaultManager];

        // The job's name, from the folder's name.
        NSString *label = [FMKeepAlive labelForFolder:@"Main"];
        check([label isEqualToString:@"com.fuzzymacro.keepalive.Main"], @"label for a plain name", label);
        NSCharacterSet *safe = [NSCharacterSet characterSetWithCharactersInString:@"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.-_"];
        NSArray<NSString *> *odd = @[@"Fuzzy & Macro", @"Fuzzy Macro", @"日本語", @"a/b"];
        for (NSString *folder in odd) {
            NSString *name = [[FMKeepAlive labelForFolder:folder] substringFromIndex:@"com.fuzzymacro.keepalive.".length];
            BOOL clean = name.length && [name rangeOfCharacterFromSet:safe.invertedSet].location == NSNotFound;
            check(clean, [NSString stringWithFormat:@"label for “%@” is only letters, digits, - . _", folder], name);
        }
        // Names that differ only in characters a label can't hold still get their own label.
        NSSet *distinct = [NSSet setWithArray:@[[FMKeepAlive labelForFolder:@"a&b"], [FMKeepAlive labelForFolder:@"a*b"], [FMKeepAlive labelForFolder:@"a?b"], [FMKeepAlive labelForFolder:@"a-b"]]];
        check(distinct.count == 4, @"labels for names that differ only in unsafe characters are distinct", nil);
        check([[FMKeepAlive labelForFolder:@"a&b"] isEqualToString:[FMKeepAlive labelForFolder:@"a&b"]], @"label is the same each time", nil);
        // A folder's name and the name made from another folder's never read the same, whichever characters the
        // folder holds, and "_" and a byte written as "_" plus hex digits are kept apart too.
        check([[FMKeepAlive nameForFolder:@"Fuzzy Macro"] isEqualToString:@"Fuzzy_20Macro"], @"name for a folder with a space", [FMKeepAlive nameForFolder:@"Fuzzy Macro"]);
        check([[FMKeepAlive nameForFolder:@"Fuzzy_20Macro"] isEqualToString:@"Fuzzy_5f20Macro"], @"a folder named like another's encoded name is encoded in turn", [FMKeepAlive nameForFolder:@"Fuzzy_20Macro"]);
        check([[FMKeepAlive nameForFolder:@"日本語"] isEqualToString:@"_e6_97_a5_e6_9c_ac_e8_aa_9e"], @"name for a folder outside ASCII", [FMKeepAlive nameForFolder:@"日本語"]);
        NSArray *folders = @[@"Fuzzy Macro", @"Fuzzy-Macro-dd73db", @"Fuzzy-Macro", @"Fuzzy_20Macro", @"Fuzzy Macro ", @"fuzzy macro", @"Main", @"Main ", @"Fuzzy & Macro", @"日本語"];
        NSMutableSet *names = [NSMutableSet set];
        for (NSString *one in folders) [names addObject:[FMKeepAlive nameForFolder:one]];
        check(names.count == folders.count, @"ten folder names give ten job names", names.description);
        check([[FMKeepAlive logPathForFolder:@"Fuzzy Macro" home:home] isEqualToString:[home stringByAppendingPathComponent:@"Library/Logs/FuzzyMacro/keepalive-Fuzzy_20Macro.log"]],
              @"the log's name comes from the same encoding", [FMKeepAlive logPathForFolder:@"Fuzzy Macro" home:home]);
        // A name over 60 characters is shortened to 61: its first 52 and 8 hex digits of a digest of the whole
        // folder name, so the job's file stays short however long the folder's name is. "é" is two bytes, so six
        // characters.
        check([[FMKeepAlive nameForFolder:repeat(@"é", 10)] isEqualToString:repeat(@"_c3_a9", 10)], @"a name of exactly 60 characters is kept as it is", [FMKeepAlive nameForFolder:repeat(@"é", 10)]);
        NSString *eleven = [FMKeepAlive nameForFolder:repeat(@"é", 11)], *twelve = [FMKeepAlive nameForFolder:repeat(@"é", 12)];
        check([eleven isEqualToString:[repeat(@"_c3_a9", 8) stringByAppendingString:@"_c3_-31de13a7"]], @"a name of 66 characters is cut to 61 and ends in its digest", eleven);
        check([twelve isEqualToString:[repeat(@"_c3_a9", 8) stringByAppendingString:@"_c3_-ab9754c8"]] && ![eleven isEqualToString:twelve],
              @"two long names with the same start differ in their digest", twelve);
        NSString *days = [FMKeepAlive nameForFolder:repeat(@"日", 25)];
        NSString *jobFile = [[FMKeepAlive plistPathForFolder:repeat(@"日", 25) home:home] lastPathComponent];
        check([days isEqualToString:[repeat(@"_e6_97_a5", 5) stringByAppendingString:@"_e6_97_-039eabce"]], @"25 CJK characters give a 61-character name", days);
        check(jobFile.length == 92 && jobFile.length < 255, @"the job's file name for them is 92 characters, under the 255 limit", jobFile);
        NSString *seventy = [FMKeepAlive nameForFolder:repeat(@"a", 70)];
        check([seventy isEqualToString:[repeat(@"a", 52) stringByAppendingString:@"-6bd5e503"]], @"a plain name over 60 characters is cut the same way", seventy);
        // Every shortened name is 61 characters, one more than any name kept as it is, so the two kinds never read
        // the same: a folder named exactly like a long folder's shortened name is over the limit too, and is
        // shortened in turn to a digest of its own name, so the two don't share a job.
        for (NSString *name in @[eleven, twelve, days, seventy])
            check(name.length == 61, @"every shortened name is 61 characters long, longer than any name kept as it is", name);
        NSString *sixtyOne = [FMKeepAlive nameForFolder:repeat(@"a", 61)];
        check(sixtyOne.length == 61 && ![sixtyOne isEqualToString:repeat(@"a", 61)], @"a name of exactly 61 characters is shortened, never kept as it is", sixtyOne);
        NSString *lookalike = [FMKeepAlive nameForFolder:seventy];
        check([lookalike isEqualToString:[repeat(@"a", 52) stringByAppendingString:@"-a59c639f"]] && ![lookalike isEqualToString:seventy],
              @"a folder named like a long folder's shortened name gets a job of its own", lookalike);

        // The job for an instance whose path has spaces.
        NSString *macro = [work stringByAppendingPathComponent:@"instances/Fuzzy Macro/macro"];
        NSDictionary *job = [FMKeepAlive jobForFolder:@"Fuzzy Macro" macroPath:macro home:home];
        NSString *log = [home stringByAppendingPathComponent:@"Library/Logs/FuzzyMacro/keepalive-Fuzzy_20Macro.log"];
        NSDictionary *expected = @{@"Label": [FMKeepAlive labelForFolder:@"Fuzzy Macro"],
                                   @"ProgramArguments": @[@"/bin/bash", [macro stringByAppendingPathComponent:@"run_macro.command"]],
                                   @"EnvironmentVariables": @{@"PATH": @"/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin:/usr/sbin:/sbin"},
                                   @"RunAtLoad": @YES, @"KeepAlive": @{@"SuccessfulExit": @NO}, @"ThrottleInterval": @60,
                                   @"StandardOutPath": log, @"StandardErrorPath": log};
        check([job isEqual:expected], @"job for an instance path with spaces", [job description]);
        check([[FMKeepAlive plistPathForFolder:@"Main" home:home] isEqualToString:[home stringByAppendingPathComponent:@"Library/LaunchAgents/com.fuzzymacro.keepalive.Main.plist"]], @"plist path", nil);
        NSData *file = [NSPropertyListSerialization dataWithPropertyList:job format:NSPropertyListXMLFormat_v1_0 options:0 error:nil];
        id read = file ? [NSPropertyListSerialization propertyListWithData:file options:0 format:nil error:nil] : nil;
        check([read isEqual:job], @"job is a valid plist", nil);

        // On: the file is written, then the earlier job is unloaded and the new one loaded, in that order.
        check([fm createDirectoryAtPath:[macro stringByAppendingPathComponent:@"src"] withIntermediateDirectories:YES attributes:nil error:nil], @"make the macro folder", nil);
        check([fm createFileAtPath:[macro stringByAppendingPathComponent:@"run_macro.command"] contents:nil attributes:nil], @"make run_macro.command", nil);
        check(![keep isOnForFolder:@"Fuzzy Macro"], @"off before it is turned on", nil);
        NSError *error = nil;
        check([keep turnOnForFolder:@"Fuzzy Macro" macroPath:macro error:&error], @"turn on", error.localizedDescription);
        NSString *plist = [FMKeepAlive plistPathForFolder:@"Fuzzy Macro" home:home];
        check([keep isOnForFolder:@"Fuzzy Macro"], @"on after it is turned on", nil);
        check([fm fileExistsAtPath:log.stringByDeletingLastPathComponent], @"log folder made", nil);
        NSString *target = [NSString stringWithFormat:@"gui/%@/%@", uid, [FMKeepAlive labelForFolder:@"Fuzzy Macro"]];
        NSArray *lines = [calls(work) componentsSeparatedByString:@"\n"];
        check([lines containsObject:[NSString stringWithFormat:@"launchctl bootout %@", target]] &&
              [lines containsObject:[NSString stringWithFormat:@"launchctl bootstrap gui/%@ %@", uid, plist]] &&
              [lines indexOfObject:[NSString stringWithFormat:@"launchctl bootout %@", target]] < [lines indexOfObject:[NSString stringWithFormat:@"launchctl bootstrap gui/%@ %@", uid, plist]] &&
              lines.count == 3 && [lines[2] isEqualToString:@""],
              @"on calls bootout, then bootstrap", calls(work));
        NSDictionary *written = [NSPropertyListSerialization propertyListWithData:[NSData dataWithContentsOfFile:plist] options:0 format:nil error:nil];
        check([written isEqual:expected], @"the file on disk holds the job", nil);
        // Turning it on again replaces the job the same way.
        clearCalls(work);
        check([keep turnOnForFolder:@"Fuzzy Macro" macroPath:macro error:&error], @"turn on again", error.localizedDescription);
        check([calls(work) componentsSeparatedByString:@"\n"].count == 3, @"turning on again unloads and loads once more", calls(work));

        setenv("STUB_FAIL_BOOTOUT", "1", 1);
        setenv("STUB_LIST", "321\t0\tcom.fuzzymacro.keepalive.Fuzzy_20Macro\n-\t1\tcom.fuzzymacro.keepalive.Idle", 1);
        NSDictionary *jobs = [keep runningJobs];
        check([jobs[@"com.fuzzymacro.keepalive.Fuzzy_20Macro"] isEqual:@321] && [jobs[@"com.fuzzymacro.keepalive.Idle"] isEqual:@0],
              @"distinguishes running and idle jobs", jobs.description);
        check(![keep turnOffForFolder:@"Fuzzy Macro" error:&error] && [keep isOnForFolder:@"Fuzzy Macro"] &&
              [error.localizedDescription containsString:@"Unload refused"], @"failed unload retains setting", error.localizedDescription);
        setenv("STUB_FAIL_LIST", "1", 1);
        check(![keep turnOffForFolder:@"Fuzzy Macro" error:&error] && [keep isOnForFolder:@"Fuzzy Macro"], @"unknown job state retains setting", nil);
        unsetenv("STUB_FAIL_LIST");
        unsetenv("STUB_LIST");
        check([keep turnOffForFolder:@"Fuzzy Macro" error:&error] && ![keep isOnForFolder:@"Fuzzy Macro"], @"already unloaded can be disabled", nil);
        unsetenv("STUB_FAIL_BOOTOUT");
        check([keep turnOnForFolder:@"Fuzzy Macro" macroPath:macro error:&error] && [keep unloadFolder:@"Fuzzy Macro" error:&error]
              && [keep isOnForFolder:@"Fuzzy Macro"], @"close preserves the next login", nil);
        error = nil;

        // Off: the job is unloaded and its file removed. The log stays.
        clearCalls(work);
        check([keep turnOffForFolder:@"Fuzzy Macro" error:&error], @"turn off", error.localizedDescription);
        check(![keep isOnForFolder:@"Fuzzy Macro"] && ![fm fileExistsAtPath:plist], @"file removed", nil);
        check([calls(work) isEqualToString:[NSString stringWithFormat:@"launchctl bootout %@\n", target]], @"off calls bootout", calls(work));
        check([fm fileExistsAtPath:log.stringByDeletingLastPathComponent], @"log folder stays", nil);
        clearCalls(work);
        check([keep turnOffForFolder:@"Fuzzy Macro" error:&error] && ![keep isOnForFolder:@"Fuzzy Macro"] && [calls(work) isEqualToString:[NSString stringWithFormat:@"launchctl bootout %@\n", target]],
              @"turning off what is off only unloads", calls(work));

        // An instance with no macro can't be kept running, and nothing is told to launchd.
        clearCalls(work);
        BOOL empty = [keep turnOnForFolder:@"Empty" macroPath:[work stringByAppendingPathComponent:@"instances/Empty/macro"] error:&error];
        check(!empty && error && ![fm fileExistsAtPath:[FMKeepAlive plistPathForFolder:@"Empty" home:home]] && calls(work).length == 0,
              @"no run_macro.command is refused before launchd is involved", error.localizedDescription);

        // A file that can't be written: an error says so, and neither the job nor launchd changes.
        NSString *locked = [FMKeepAlive plistPathForFolder:@"Locked" home:home];
        check([keep turnOnForFolder:@"Locked" macroPath:macro error:&error], @"turn on the one to lock", error.localizedDescription);
        NSData *before = [NSData dataWithContentsOfFile:locked];
        clearCalls(work);
        [fm setAttributes:@{NSFilePosixPermissions: @0555} ofItemAtPath:locked.stringByDeletingLastPathComponent error:nil];
        [fm setAttributes:@{NSFilePosixPermissions: @0444} ofItemAtPath:locked error:nil];
        error = nil;
        BOOL wrote = [keep turnOnForFolder:@"Locked" macroPath:macro error:&error];
        [fm setAttributes:@{NSFilePosixPermissions: @0755} ofItemAtPath:locked.stringByDeletingLastPathComponent error:nil];
        check(!wrote && error && [error.localizedDescription hasPrefix:@"Could not write the launch agent"], @"an unwritable file is an error", error.localizedDescription);
        check(calls(work).length == 0, @"an unwritable file changes nothing in launchd", calls(work));
        check([[NSData dataWithContentsOfFile:locked] isEqual:before] && [keep isOnForFolder:@"Locked"], @"the file that could not be written is as it was", nil);

        // launchd refusing to load a job that was off removes the file again, so the switch doesn't show on.
        clearCalls(work);
        setenv("STUB_FAIL_BOOTSTRAP", "1", 1);
        error = nil;
        BOOL loaded = [keep turnOnForFolder:@"Refused" macroPath:macro error:&error];
        unsetenv("STUB_FAIL_BOOTSTRAP");
        check(!loaded && error && [error.localizedDescription hasPrefix:@"launchd could not load"] && [error.localizedDescription containsString:@"Input/output error"],
              @"a load launchd refuses is an error with launchd's reason", error.localizedDescription);
        check(![fm fileExistsAtPath:[FMKeepAlive plistPathForFolder:@"Refused" home:home]] && ![keep isOnForFolder:@"Refused"], @"the refused file is removed", nil);
        check([calls(work) containsString:[NSString stringWithFormat:@"launchctl bootout gui/%@/com.fuzzymacro.keepalive.Refused", uid]], @"a refused load still unloaded the earlier job first", calls(work));

        printf("%s: %d failure%s\n", failures ? "FAILED" : "PASSED", failures, failures == 1 ? "" : "s");
        return failures ? 1 : 0;
    }
}
