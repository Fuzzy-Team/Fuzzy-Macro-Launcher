#import "FMWindowController.h"
#import <QuartzCore/QuartzCore.h>
#import "FMLauncher.h"
#import "FMStyle.h"
#import "FMPermissions.h"
#import <ApplicationServices/ApplicationServices.h>
#import <Carbon/Carbon.h>
#import "FMSetupView.h"
#import "FMProfilesView.h"
#import "FMSettingsView.h"
#import <UserNotifications/UserNotifications.h>
#include <fcntl.h>
#include <signal.h>
#include <libproc.h>
#include <sys/proc.h>

// The launcher window's app. window/launch.py gives it this identifier.
static NSString *const FMMacroWindowIdentifier = @"com.fuzzyteam.fuzzymacrolauncher.window";

static unsigned long long FMStartTime(pid_t pid) {
    struct proc_bsdinfo info = {0};
    if (pid <= 1 || proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &info, sizeof info) != sizeof info ||
        info.pbi_uid != getuid() || info.pbi_status == SZOMB) return 0;
    return info.pbi_start_tvsec * 1000000ULL + info.pbi_start_tvusec;
}


// Alerts are dark too, on every macOS version.
static NSAlert *FMAlert(void) {
    NSAlert *alert = [NSAlert new];
    alert.window.appearance = [NSAppearance appearanceNamed:NSAppearanceNameVibrantDark];
    return alert;
}

// The macro matches colors on screen, which needs the main display on sRGB. A profile already named sRGB stays.
static void FMUseSRGBDisplay(void) {
    CFUUIDRef display = CGDisplayCreateUUIDFromDisplayID(CGMainDisplayID());
    if (!display) return;
    NSDictionary *info = CFBridgingRelease(ColorSyncDeviceCopyDeviceInfo(kColorSyncDisplayDeviceClass, display));
    NSURL *current = info[(__bridge NSString *)kColorSyncCustomProfiles][@"1"];
    NSURL *sRGB = [NSURL fileURLWithPath:@"/System/Library/ColorSync/Profiles/sRGB Profile.icc"];
    if (![current.lastPathComponent containsString:@"sRGB"]) {
        NSDictionary *profiles = @{(__bridge NSString *)kColorSyncDeviceDefaultProfileID: sRGB};
        ColorSyncDeviceSetCustomProfiles(kColorSyncDisplayDeviceClass, display, (__bridge CFDictionaryRef)profiles);
    }
    CFRelease(display);
}

// The macro's key presses assume the ABC layout. Adds it if it isn't turned on, and switches to it.
static void FMUseABCKeyboard(void) {
    NSDictionary *wanted = @{(__bridge NSString *)kTISPropertyInputSourceID: @"com.apple.keylayout.ABC"};
    NSArray *sources = CFBridgingRelease(TISCreateInputSourceList((__bridge CFDictionaryRef)wanted, true));
    if (!sources.count) return;
    TISInputSourceRef abc = (__bridge TISInputSourceRef)sources.firstObject;
    TISEnableInputSource(abc);
    TISSelectInputSource(abc);
}

// What's new in a release, to scroll through under an alert's text.
static NSView *FMNotes(NSString *notes) {
    NSScrollView *scroll = [[NSScrollView alloc] initWithFrame:NSMakeRect(0, 0, 360, 150)];
    NSTextView *text = [[NSTextView alloc] initWithFrame:scroll.bounds];
    text.string = [notes stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]];
    text.font = [NSFont systemFontOfSize:12];
    text.textColor = FMText;
    text.editable = NO;
    text.drawsBackground = NO;
    text.textContainerInset = NSMakeSize(6, 8);
    text.autoresizingMask = NSViewWidthSizable;
    // The text sets its own height from how long it is, and the scroll view starts at the top of it.
    text.verticallyResizable = YES;
    text.horizontallyResizable = NO;
    text.maxSize = NSMakeSize(CGFLOAT_MAX, CGFLOAT_MAX);
    text.textContainer.widthTracksTextView = YES;
    scroll.documentView = text;
    // Selectable text takes the alert's focus and the alert scrolls it to the end of its first line, which
    // leaves a long list scrolled down.
    text.selectable = NO;
    scroll.hasVerticalScroller = YES;
    scroll.drawsBackground = NO;
    scroll.wantsLayer = YES;
    scroll.layer.cornerRadius = 6;
    scroll.layer.borderWidth = 1;
    scroll.layer.borderColor = FMBorder.CGColor;
    return scroll;
}

// The macro's CPU and memory, like "CPU 23% · Memory 640 MB". CPU is a share of one core, as Activity Monitor shows it.
static NSString *FMUsageText(NSDictionary *usage) {
    return [NSString stringWithFormat:@"CPU %.0f%% · Memory %.0f MB", [usage[@"cpu"] doubleValue], [usage[@"memory"] doubleValue] / 1048576];
}

// A schedule's time, like 23:00, the way this Mac shows times.
static NSString *FMClock(NSString *time) {
    NSArray *parts = [time componentsSeparatedByString:@":"];
    if (parts.count != 2) return time;
    NSDateComponents *components = [NSDateComponents new];
    components.hour = [parts[0] integerValue];
    components.minute = [parts[1] integerValue];
    NSDate *date = [[NSCalendar currentCalendar] dateFromComponents:components];
    NSDateFormatter *formatter = [NSDateFormatter new];
    formatter.dateStyle = NSDateFormatterNoStyle;
    formatter.timeStyle = NSDateFormatterShortStyle;
    return date ? [formatter stringFromDate:date] : time;
}

// Whether minute is inside a run from start to stop, which may go past midnight. All are like 23:00.
static BOOL FMInSchedule(NSString *minute, NSString *start, NSString *stop) {
    if ([start compare:stop] == NSOrderedAscending) return [minute compare:start] != NSOrderedAscending && [minute compare:stop] == NSOrderedAscending;
    return [minute compare:start] != NSOrderedAscending || [minute compare:stop] == NSOrderedAscending;
}

// An instance in the sidebar: the selected one gets a soft honey tint and honey text, unless Profiles or Settings
// is showing, which then has the tint instead.
@interface FMRowView : NSTableRowView
@property (nonatomic) BOOL muted;
@end

@implementation FMRowView
- (void)drawSelectionInRect:(NSRect)dirtyRect {
    if (_muted) return;
    [FMColor(0xAB8062, 0.15) setFill];
    [[NSBezierPath bezierPathWithRoundedRect:NSInsetRect(self.bounds, 12, 2) xRadius:8 yRadius:8] fill];
}
- (NSBackgroundStyle)interiorBackgroundStyle { return NSBackgroundStyleLight; }
- (void)recolor {
    NSTableCellView *cell = self.numberOfColumns ? [self viewAtColumn:0] : nil;
    cell.textField.textColor = self.selected && !_muted ? FMHoney : FMText;
}
- (void)setMuted:(BOOL)muted { _muted = muted; [self recolor]; self.needsDisplay = YES; }
- (void)setSelected:(BOOL)selected { [super setSelected:selected]; [self recolor]; }
- (void)didAddSubview:(NSView *)view { [super didAddSubview:view]; [self recolor]; }
@end

@interface FMWindowController () <NSTableViewDataSource, NSTableViewDelegate, NSMenuDelegate, NSTextFieldDelegate, NSWindowDelegate>
@end

@implementation FMWindowController {
    FMLauncher *_launcher;
    NSArray<FMInstance *> *_instances;
    NSArray<FMRelease *> *_releases;
    NSTableView *_table;
    NSTextField *_title, *_subtitle, *_state, *_detail;
    FMButton *_play;
    // Permissions and the search for macros, over the instance's side of the window while it shows.
    FMSetupView *_setup;
    BOOL _scanning;
    // Profiles and how instances share them, over the instance's side of the window while it shows.
    FMProfilesView *_profilesPage;
    NSView *_remotePage;
    FMButton *_remoteButton, *_pairButton;
    NSArray<NSButton *> *_permissions;
    NSTextField *_viewerIDs, *_remoteNote, *_remoteTitle;
    FMSettingsView *_settingsPage;
    FMButton *_addButton, *_profilesButton, *_settingsButton, *_moreButton, *_changeButton;
    // Offered when a newer version than the instance's is out.
    FMButton *_updateButton;
    BOOL _checking;
    // Offered when a newer launcher is out. Once its update is on the way, quitting doesn't ask.
    FMButton *_launcherButton, *_migrateButton;
    // Existance Macro folders found on this Mac that haven't been migrated or dismissed.
    NSArray<NSString *> *_existance;
    FMLauncherUpdate *_launcherUpdate;
    BOOL _updatingLauncher;
    // The macro's state in the menu bar, when that's turned on.
    NSStatusItem *_statusItem;
    // Closed with Stay open in the background on: no Dock icon, and the menu bar item shows whatever its setting.
    BOOL _menuBarOnly;
    // Search and errors-only over the log. _logRaw is the log's text before they apply.
    NSSearchField *_logSearch;
    NSButton *_errorsOnly;
    NSMutableString *_logRaw;
    // Copy, save and export the log, which the macro writes even when it can't start.
    FMButton *_copyButton;
    NSArray<FMButton *> *_logButtons;
    // Everything that belongs to the selected instance, hidden when there is none.
    NSArray<NSView *> *_instanceViews;
    NSView *_stateDot;
    NSView *_stateBox;
    NSLayoutConstraint *_stateLeading;
    FMProgressBar *_progress;
    NSTextView *_logView;
    NSString *_logFolder;
    unsigned long long _logOffset;
    BOOL _checkingLauncher;
    BOOL _busy;
    NSString *_busyMessage;
    // A note under the state, like "Stopped with an error", until the next launch.
    NSString *_notice;
    // The macro: started, then its window opened, then closing. Only one runs at a time.
    NSTask *_task;
    pid_t _recoveredPID;
    BOOL _agentOwned, _checkingJobs;
    NSDate *_lastJobCheck;
    unsigned long long _birth;
    BOOL _checkedRun;
    NSTask *_remoteMonitor;
    // Whether the Python environment still has to be updated for this version of the launcher, and whether it's
    // being replaced now, which keeps the Remote bridge closed.
    BOOL _environmentsPending;
    BOOL _updatingEnvironments, _replacingEnvironment;
    // The last macro update asked for from the Remote dashboard: folder, state (updating, updated or failed) and
    // version. _sharedUpdates is what the Remote bridge was last told.
    NSDictionary *_remoteUpdate, *_sharedUpdates;
    NSString *_runningFolder;
    BOOL _opened, _closing, _probing;
    // The macro's own run state, from a file it writes: 0 stopping, 1 starting, 2 running, 4 reconnecting,
    // 6 paused, 3 ready. -1 until it writes one, which older versions never do.
    NSInteger _macroState;
    NSString *_stateFile;
    // What to do once the running macro has closed.
    void (^_afterClose)(void);
    // The version picker while it is open.
    NSPopUpButton *_versionPopup;
    NSButton *_betaBox;
    NSString *_pickerCurrent;
    BOOL _pickerOnCommit;
    // The version picker's commit rows, and the alert it's in.
    NSString *_pickerCommit;
    NSView *_pickerBox;
    NSAlert *_pickerAlert;
    NSButton *_pickerInstall;
    NSTextField *_commitNote, *_commitField;
    NSPopUpButton *_branchPopup, *_commitPopup;
    // Counts commit loads, so a slow one doesn't fill a picker that's moved on.
    NSUInteger _commitLoad;
    // When the macro last stopped with an error, for the limit on starting it again. A restart that's waiting
    // goes ahead only while _restartToken is unchanged; launching or closing anything changes it.
    NSMutableArray<NSDate *> *_crashes;
    NSUInteger _restartToken;
    // Scheduled runs: the minute last checked, like 23:00, and the instance whose start is due this minute.
    NSString *_scheduleMinute;
    NSString *_scheduleDue;
    // Whether _scheduleDue came due while the environment updated, so it waits past its minute.
    BOOL _scheduleWaits;
    // Why the next run starts and how the running one was asked to close, for the run history. nil is you.
    NSString *_startReason;
    NSString *_stopReason;
    // The running macro's CPU and memory, measured every 2 seconds, and its recent history for Export Debug.
    NSDictionary *_usage;
    NSMutableArray<NSString *> *_usageRows;
    NSString *_usageFolder;
    NSDate *_usageCheckedAt;
    BOOL _measuring;
    // When updates were last looked for. The launcher stays open for schedules, so it looks again now and then.
    NSDate *_updatesCheckedAt;
}

- (instancetype)init {
    NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, 900, 600)
                                                   styleMask:NSWindowStyleMaskTitled | NSWindowStyleMaskClosable |
                                                             NSWindowStyleMaskMiniaturizable | NSWindowStyleMaskResizable |
                                                             NSWindowStyleMaskFullSizeContentView
                                                     backing:NSBackingStoreBuffered defer:NO];
    if ((self = [super initWithWindow:window])) {
        _launcher = [FMLauncher new];
        window.releasedWhenClosed = NO;
        window.delegate = self;
        window.title = @"Fuzzy Macro Launcher";
        window.titleVisibility = NSWindowTitleHidden;
        window.titlebarAppearsTransparent = YES;
        window.movableByWindowBackground = YES;
        window.backgroundColor = FMBackground;
        window.appearance = [NSAppearance appearanceNamed:NSAppearanceNameVibrantDark];
        window.contentMinSize = NSMakeSize(820, 480);
        [window center];
        window.frameAutosaveName = @"Main";
        [self buildInterface];
        [self reloadSelecting:[_launcher settings][@"selected"]];
        if ([_launcher settings][@"setupDone"]) [self findExisting]; else [self showSetup:nil];
        [self checkForUpdates];
        [self checkLauncher:NO];
        _updatesCheckedAt = [NSDate date];
        _crashes = [NSMutableArray array];
        _usageRows = [NSMutableArray array];
        // The login item names where the app is, which changes if the app moves.
        if (_launcher.opensAtLogin) _launcher.opensAtLogin = YES;
        __weak FMWindowController *weakSelf = self;
        _launcher.releaseEnvironment = ^{ dispatch_sync(dispatch_get_main_queue(), ^{ [weakSelf stopRemoteMonitor]; }); };
        _environmentsPending = _launcher.environmentsPending;
        // Follows the log as the macro writes it, and notices when the macro's window opens.
        [NSTimer scheduledTimerWithTimeInterval:0.5 target:self selector:@selector(tick:) userInfo:nil repeats:YES];
        NSNotificationCenter *apps = [NSWorkspace sharedWorkspace].notificationCenter;
        [apps addObserver:self selector:@selector(appsChanged:) name:NSWorkspaceDidLaunchApplicationNotification object:nil];
        [apps addObserver:self selector:@selector(appsChanged:) name:NSWorkspaceDidTerminateApplicationNotification object:nil];
    }
    return self;
}

#pragma mark - Layout

- (void)buildInterface {
    NSView *content = self.window.contentView;

    NSView *sidebar = FMPanel(FMSurface);
    NSView *divider = FMPanel(FMBorder);
    NSTextField *header = FMLabel(@"Instances", 12, @"Medium", FMDim);

    NSTableColumn *column = [[NSTableColumn alloc] initWithIdentifier:@"instance"];
    _table = [NSTableView new];
    [_table addTableColumn:column];
    _table.headerView = nil;
    _table.rowHeight = 54;
    _table.intercellSpacing = NSMakeSize(0, 2);
    _table.backgroundColor = [NSColor clearColor];
    _table.focusRingType = NSFocusRingTypeNone;
    _table.selectionHighlightStyle = NSTableViewSelectionHighlightStyleRegular;
    _table.dataSource = self;
    _table.delegate = self;
    _table.columnAutoresizingStyle = NSTableViewUniformColumnAutoresizingStyle;
    NSScrollView *scroll = [NSScrollView new];
    scroll.documentView = _table;
    scroll.hasVerticalScroller = YES;
    scroll.autohidesScrollers = YES;
    scroll.drawsBackground = NO;
    scroll.translatesAutoresizingMaskIntoConstraints = NO;

    // New Instance and Add Existing, from the + by the heading.
    _addButton = [self iconButton:@"new" tip:@"New Instance or Add Existing" action:@selector(showAddMenu:)];
    _profilesButton = [[FMButton alloc] initWithTitle:@"Profiles" style:FMButtonNav target:self action:@selector(showProfiles:)];
    _profilesButton.icon = @"profiles";
    _remoteButton = [[FMButton alloc] initWithTitle:@"Remote Access" style:FMButtonNav target:self action:@selector(showRemote:)];
    _remoteButton.icon = @"profiles";
    _settingsButton = [[FMButton alloc] initWithTitle:@"Settings" style:FMButtonNav target:self action:@selector(showSettings:)];
    _settingsButton.icon = @"settings";
    _launcherButton = [[FMButton alloc] initWithTitle:@"Update Launcher" style:FMButtonPrimary target:self action:@selector(updateLauncher:)];
    _launcherButton.compact = YES;
    _launcherButton.hidden = YES;
    _migrateButton = [[FMButton alloc] initWithTitle:@"Migrate Existance Macro" style:FMButtonPrimary target:self action:@selector(migrateFound:)];
    _migrateButton.compact = YES;
    _migrateButton.hidden = YES;
    NSStackView *sidebarTools = [NSStackView stackViewWithViews:@[_migrateButton, _launcherButton, _profilesButton, _remoteButton, _settingsButton]];
    sidebarTools.orientation = NSUserInterfaceLayoutOrientationVertical;
    sidebarTools.spacing = 2;
    sidebarTools.translatesAutoresizingMaskIntoConstraints = NO;
    for (NSView *view in sidebarTools.views) [view.widthAnchor constraintEqualToAnchor:sidebarTools.widthAnchor].active = YES;
    [sidebarTools setCustomSpacing:10 afterView:_launcherButton];
    [sidebarTools setCustomSpacing:10 afterView:_migrateButton];

    _title = FMLabel(@"", 30, @"SemiBold", FMText);
    _subtitle = FMLabel(@"", 14, @"Regular", FMDim);
    _play = [[FMButton alloc] initWithTitle:@"Launch" style:FMButtonPrimary target:self action:@selector(play:)];
    _play.keyEquivalent = @"\r";

    // What the macro is doing, beside the button that controls it. While the launcher works, it shows
    // that work and its progress instead.
    _stateDot = FMPanel(FMIdle);
    _stateDot.layer.cornerRadius = 4;
    _state = FMLabel(@"", 15, @"Medium", FMText);
    _detail = FMLabel(@"", 12, @"Regular", FMDim);
    _progress = [FMProgressBar new];
    NSStackView *stateLine = [NSStackView stackViewWithViews:@[_stateDot, _state]];
    stateLine.spacing = 8;
    stateLine.alignment = NSLayoutAttributeCenterY;
    NSStackView *stateBox = [NSStackView stackViewWithViews:@[stateLine, _detail, _progress]];
    stateBox.orientation = NSUserInterfaceLayoutOrientationVertical;
    stateBox.spacing = 4;
    stateBox.alignment = NSLayoutAttributeLeading;
    stateBox.translatesAutoresizingMaskIntoConstraints = NO;
    _stateBox = stateBox;

    // The rest of what the instance can do is under More, and under a right click on it in the sidebar.
    _moreButton = [self iconButton:@"more" tip:@"More" action:@selector(showMore:)];
    NSMenu *rowMenu = [NSMenu new];
    rowMenu.delegate = self;
    _table.menu = rowMenu;
    _table.target = self;
    _table.action = @selector(rowClicked:);

    // The version line: the update when there is one, and Change Version.
    _updateButton = [[FMButton alloc] initWithTitle:@"Update" style:FMButtonPrimary target:self action:@selector(update:)];
    _updateButton.compact = YES;
    _updateButton.hidden = YES;
    _changeButton = [[FMButton alloc] initWithTitle:@"Change Version" style:FMButtonQuiet target:self action:@selector(changeVersion:)];
    _changeButton.compact = YES;
    NSStackView *versionLine = [NSStackView stackViewWithViews:@[_subtitle, _updateButton, _changeButton]];
    versionLine.spacing = 10;
    [versionLine setCustomSpacing:14 afterView:_subtitle];
    versionLine.alignment = NSLayoutAttributeCenterY;
    versionLine.translatesAutoresizingMaskIntoConstraints = NO;

    NSTextField *logHeader = FMLabel(@"Log", 12, @"Medium", FMDim);
    _copyButton = [self iconButton:@"copy" tip:@"Copy the Log" action:@selector(copyLog:)];
    FMButton *saveLog = [self iconButton:@"save" tip:@"Save the Log…" action:@selector(saveLog:)];
    FMButton *exportDebug = [self iconButton:@"bug" tip:@"Export Debug…" action:@selector(exportDebug:)];
    FMButton *clearLog = [self iconButton:@"trash" tip:@"Clear the Log…" action:@selector(clearLog:)];
    clearLog.style = FMButtonDangerous;
    _logButtons = @[_copyButton, saveLog, exportDebug, clearLog];
    NSStackView *logTools = [NSStackView stackViewWithViews:_logButtons];
    logTools.spacing = 6;
    logTools.translatesAutoresizingMaskIntoConstraints = NO;
    NSView *logPanel = FMPanel(FMSurface);
    logPanel.layer.cornerRadius = 8;
    logPanel.layer.borderWidth = 1;
    logPanel.layer.borderColor = FMBorder.CGColor;
    logPanel.layer.masksToBounds = YES;
    _logView = [[NSTextView alloc] initWithFrame:NSMakeRect(0, 0, 400, 100)];
    _logView.editable = NO;
    _logView.drawsBackground = NO;
    _logView.textContainerInset = NSMakeSize(10, 10);
    _logView.minSize = NSMakeSize(0, 0);
    _logView.maxSize = NSMakeSize(CGFLOAT_MAX, CGFLOAT_MAX);
    _logView.verticallyResizable = YES;
    _logView.horizontallyResizable = NO;
    _logView.autoresizingMask = NSViewWidthSizable;
    _logView.textContainer.containerSize = NSMakeSize(400, CGFLOAT_MAX);
    _logView.textContainer.widthTracksTextView = YES;
    NSScrollView *logScroll = [NSScrollView new];
    logScroll.documentView = _logView;
    logScroll.hasVerticalScroller = YES;
    logScroll.autohidesScrollers = YES;
    logScroll.drawsBackground = NO;
    logScroll.translatesAutoresizingMaskIntoConstraints = NO;
    [logPanel addSubview:logScroll];

    // Search and errors-only, between the log's name and its buttons.
    _logSearch = [NSSearchField new];
    _logSearch.placeholderString = @"Search the log";
    _logSearch.target = self;
    _logSearch.action = @selector(logFilterChanged:);
    _logSearch.sendsSearchStringImmediately = YES;
    _logSearch.translatesAutoresizingMaskIntoConstraints = NO;
    _errorsOnly = [NSButton checkboxWithTitle:@"Errors only" target:self action:@selector(logFilterChanged:)];
    _errorsOnly.translatesAutoresizingMaskIntoConstraints = NO;
    _logRaw = [NSMutableString string];

    _instanceViews = @[_play, _moreButton, _changeButton, logHeader, _logSearch, _errorsOnly, logTools, logPanel];

    for (NSView *view in @[sidebar, divider, header, _addButton, scroll, sidebarTools, _title, versionLine,
                           _play, stateBox, _moreButton, logHeader, _logSearch, _errorsOnly, logTools, logPanel]) {
        [content addSubview:view];
    }
    _setup = [FMSetupView new];
    _setup.hidden = YES;
    __weak FMWindowController *weakSelf = self;
    _setup.done = ^{ [weakSelf finishSetup]; };
    [content addSubview:_setup];
    _profilesPage = [FMProfilesView new];
    _profilesPage.hidden = YES;
    _profilesPage.launcher = _launcher;
    _profilesPage.exportFrom = ^(FMInstance *instance) { [weakSelf exportProfiles:instance]; };
    _profilesPage.importInto = ^(FMInstance *instance) { [weakSelf importProfiles:instance]; };
    _profilesPage.deleteProfile = ^(NSString *name, FMInstance *instance) { [weakSelf deleteProfile:name from:instance]; };
    _profilesPage.runningFolder = ^NSString *{ FMWindowController *me = weakSelf; return me ? me->_runningFolder : nil; };
    [content addSubview:_profilesPage];
    _settingsPage = [[FMSettingsView alloc] initWithLauncher:_launcher];
    _settingsPage.hidden = YES;
    _settingsPage.checkForUpdates = ^{ [weakSelf checkUpdates:nil]; };
    _settingsPage.openSetup = ^{ [weakSelf showSetup:nil]; };
    _settingsPage.menuBarOn = ^BOOL { return [weakSelf menuBarOn]; };
    _settingsPage.toggleMenuBar = ^{ [weakSelf toggleMenuBar:nil]; };
    [content addSubview:_settingsPage];
    _remoteTitle = FMLabel(@"Remote Access", 22, @"SemiBold", FMText);
    _remoteNote = FMLabel(@"", 12, @"Regular", FMDim);
    _viewerIDs = [NSTextField new];
    _viewerIDs.placeholderString = @"Discord user IDs, separated by commas";
    _pairButton = [[FMButton alloc] initWithTitle:@"Pair Remote" style:FMButtonQuiet target:self action:@selector(pairRemote:)];
    FMButton *open = [[FMButton alloc] initWithTitle:@"Dashboard" style:FMButtonQuiet target:self action:@selector(openRemoteDashboard:)];
    FMButton *save = [[FMButton alloc] initWithTitle:@"Save access" style:FMButtonPrimary target:self action:@selector(saveRemote:)];
    NSMutableArray *boxes = [NSMutableArray array];
    for (NSString *title in @[@"Allow remote controls", @"Show live stream to owner", @"Share interactive reports", @"Show recent Macro logs to owner", @"Let viewers read shared reports", @"Allow full Macro settings from the dashboard"]) {
        NSButton *box = [NSButton checkboxWithTitle:title target:nil action:nil];
        [boxes addObject:box];
    }
    _permissions = boxes;
    NSStackView *actions = [NSStackView stackViewWithViews:@[save, _pairButton, open]];
    for (NSView *button in actions.views) {
        [button.widthAnchor constraintEqualToConstant:142].active = YES;
        [button.heightAnchor constraintEqualToConstant:36].active = YES;
    }
    _remotePage = FMPanel(FMBackground);
    NSStackView *stack = [NSStackView stackViewWithViews:@[_remoteTitle,
        boxes[0], boxes[1], boxes[2], boxes[3],
        FMLabel(@"Read-only viewers · up to five Discord IDs can see status", 13, @"Medium", FMText),
        _viewerIDs, boxes[4], boxes[5], actions, _remoteNote]];
    stack.orientation = NSUserInterfaceLayoutOrientationVertical;
    stack.alignment = NSLayoutAttributeLeading;
    stack.spacing = 12;
    stack.translatesAutoresizingMaskIntoConstraints = NO;
    [_remotePage addSubview:stack];
    [stack.topAnchor constraintEqualToAnchor:_remotePage.topAnchor constant:48].active = YES;
    [stack.leadingAnchor constraintEqualToAnchor:_remotePage.leadingAnchor constant:36].active = YES;
    [stack.trailingAnchor constraintEqualToAnchor:_remotePage.trailingAnchor constant:-36].active = YES;
    _remotePage.hidden = YES;
    _remotePage.translatesAutoresizingMaskIntoConstraints = NO;
    [content addSubview:_remotePage];
    [_viewerIDs.widthAnchor constraintEqualToAnchor:stack.widthAnchor].active = YES;
    [_remotePage.leadingAnchor constraintEqualToAnchor:divider.trailingAnchor].active = YES;
    [_remotePage.trailingAnchor constraintEqualToAnchor:content.trailingAnchor].active = YES;
    [_remotePage.topAnchor constraintEqualToAnchor:content.topAnchor].active = YES;
    [_remotePage.bottomAnchor constraintEqualToAnchor:content.bottomAnchor].active = YES;
    _stateLeading = [stateBox.leadingAnchor constraintEqualToAnchor:_play.trailingAnchor constant:20];
    NSLayoutXAxisAnchor *left = divider.trailingAnchor;
    [NSLayoutConstraint activateConstraints:@[
        [_setup.topAnchor constraintEqualToAnchor:content.topAnchor],
        [_setup.bottomAnchor constraintEqualToAnchor:content.bottomAnchor],
        [_setup.leadingAnchor constraintEqualToAnchor:divider.trailingAnchor],
        [_setup.trailingAnchor constraintEqualToAnchor:content.trailingAnchor],
        [_profilesPage.topAnchor constraintEqualToAnchor:content.topAnchor],
        [_profilesPage.bottomAnchor constraintEqualToAnchor:content.bottomAnchor],
        [_profilesPage.leadingAnchor constraintEqualToAnchor:divider.trailingAnchor],
        [_profilesPage.trailingAnchor constraintEqualToAnchor:content.trailingAnchor],
        [_settingsPage.topAnchor constraintEqualToAnchor:content.topAnchor],
        [_settingsPage.bottomAnchor constraintEqualToAnchor:content.bottomAnchor],
        [_settingsPage.leadingAnchor constraintEqualToAnchor:divider.trailingAnchor],
        [_settingsPage.trailingAnchor constraintEqualToAnchor:content.trailingAnchor],
        [sidebar.topAnchor constraintEqualToAnchor:content.topAnchor],
        [sidebar.bottomAnchor constraintEqualToAnchor:content.bottomAnchor],
        [sidebar.leadingAnchor constraintEqualToAnchor:content.leadingAnchor],
        [sidebar.widthAnchor constraintEqualToConstant:250],
        [divider.topAnchor constraintEqualToAnchor:content.topAnchor],
        [divider.bottomAnchor constraintEqualToAnchor:content.bottomAnchor],
        [divider.leadingAnchor constraintEqualToAnchor:sidebar.trailingAnchor],
        [divider.widthAnchor constraintEqualToConstant:1],

        [header.topAnchor constraintEqualToAnchor:content.topAnchor constant:54],
        [header.leadingAnchor constraintEqualToAnchor:sidebar.leadingAnchor constant:24],
        [_addButton.trailingAnchor constraintEqualToAnchor:sidebar.trailingAnchor constant:-16],
        [_addButton.centerYAnchor constraintEqualToAnchor:header.centerYAnchor],
        [scroll.topAnchor constraintEqualToAnchor:header.bottomAnchor constant:10],
        [scroll.leadingAnchor constraintEqualToAnchor:sidebar.leadingAnchor],
        [scroll.trailingAnchor constraintEqualToAnchor:sidebar.trailingAnchor],
        [scroll.bottomAnchor constraintEqualToAnchor:sidebarTools.topAnchor constant:-14],
        [sidebarTools.leadingAnchor constraintEqualToAnchor:sidebar.leadingAnchor constant:12],
        [sidebarTools.trailingAnchor constraintEqualToAnchor:sidebar.trailingAnchor constant:-12],
        [sidebarTools.bottomAnchor constraintEqualToAnchor:content.bottomAnchor constant:-16],

        // Who it is: the name, with More beside it, and the version.
        [_title.topAnchor constraintEqualToAnchor:content.topAnchor constant:62],
        [_title.leadingAnchor constraintEqualToAnchor:left constant:44],
        [_title.trailingAnchor constraintLessThanOrEqualToAnchor:_moreButton.leadingAnchor constant:-16],
        [_moreButton.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [_moreButton.centerYAnchor constraintEqualToAnchor:_title.centerYAnchor],
        [versionLine.topAnchor constraintEqualToAnchor:_title.bottomAnchor constant:4],
        [versionLine.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [versionLine.trailingAnchor constraintLessThanOrEqualToAnchor:content.trailingAnchor constant:-44],

        // What it's doing: the launch button and the state of the macro.
        [_play.topAnchor constraintEqualToAnchor:versionLine.bottomAnchor constant:26],
        [_play.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [_play.widthAnchor constraintEqualToConstant:220],
        _stateLeading,
        [stateBox.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [stateBox.centerYAnchor constraintEqualToAnchor:_play.centerYAnchor],
        [_stateDot.widthAnchor constraintEqualToConstant:8],
        [_stateDot.heightAnchor constraintEqualToConstant:8],
        [_progress.widthAnchor constraintEqualToAnchor:stateBox.widthAnchor],

        // Its log, filling the rest: its name, search and buttons, then the text.
        [logHeader.topAnchor constraintEqualToAnchor:_play.bottomAnchor constant:34],
        [logHeader.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [logTools.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [logTools.centerYAnchor constraintEqualToAnchor:logHeader.centerYAnchor],
        [_errorsOnly.trailingAnchor constraintEqualToAnchor:logTools.leadingAnchor constant:-14],
        [_errorsOnly.centerYAnchor constraintEqualToAnchor:logHeader.centerYAnchor],
        [_logSearch.leadingAnchor constraintEqualToAnchor:logHeader.trailingAnchor constant:14],
        [_logSearch.trailingAnchor constraintEqualToAnchor:_errorsOnly.leadingAnchor constant:-12],
        [_logSearch.centerYAnchor constraintEqualToAnchor:logHeader.centerYAnchor],
        [logPanel.topAnchor constraintEqualToAnchor:logTools.bottomAnchor constant:10],
        [logPanel.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [logPanel.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [logPanel.bottomAnchor constraintEqualToAnchor:content.bottomAnchor constant:-28],
        [logScroll.topAnchor constraintEqualToAnchor:logPanel.topAnchor],
        [logScroll.bottomAnchor constraintEqualToAnchor:logPanel.bottomAnchor],
        [logScroll.leadingAnchor constraintEqualToAnchor:logPanel.leadingAnchor],
        [logScroll.trailingAnchor constraintEqualToAnchor:logPanel.trailingAnchor],
    ]];
}

#pragma mark - State

- (FMInstance *)selected {
    NSInteger row = _table.selectedRow;
    return row >= 0 && row < (NSInteger)_instances.count ? _instances[row] : nil;
}

- (void)reloadSelecting:(NSString *)folder {
    _instances = [_launcher instances];
    if (!_checkedRun && _instances.count) {
        _checkedRun = YES;
        NSDictionary *saved = [NSUserDefaults.standardUserDefaults dictionaryForKey:@"macroProcess"];
        pid_t pid = [saved[@"pid"] intValue];
        unsigned long long birth = [saved[@"birth"] unsignedLongLongValue];
        FMInstance *instance = [self instanceInFolder:saved[@"folder"]];
        if (instance && birth && FMStartTime(pid) == birth) {
            _task = [NSTask new]; // Identity token only. The child belongs to the previous Launcher.
            _recoveredPID = pid;
            [self trackUsageFor:instance];
            _birth = birth;
            _runningFolder = instance.folder;
            _stateFile = [instance.path stringByAppendingPathComponent:@"run_state"];
            _opened = YES;
            _macroState = -1;
        }
    }
    [self checkRunningJobs];
    [_table reloadData];
    NSUInteger row = [_instances indexOfObjectPassingTest:^BOOL(FMInstance *i, NSUInteger idx, BOOL *stop) {
        return [i.folder isEqualToString:folder];
    }];
    if (row == NSNotFound && _instances.count) row = 0;
    if (row != NSNotFound) [_table selectRowIndexes:[NSIndexSet indexSetWithIndex:row] byExtendingSelection:NO];
    [self refresh];
}

// Use the same process identity and exit checks as a macro recovered after reopening the launcher.
- (void)checkRunningJobs {
    if (_task || _busy || _checkingJobs) return;
    FMKeepAlive *keep = _launcher.keepAlive;
    BOOL enabled = NO;
    for (FMInstance *instance in _instances) {
        if ([keep isOnForFolder:instance.folder]) { enabled = YES; break; }
    }
    _lastJobCheck = [NSDate date];
    if (!enabled) return;
    _checkingJobs = YES;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSDictionary *jobs = [keep runningJobs];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_checkingJobs = NO;
            if (self->_task || self->_busy) return;
            for (FMInstance *instance in self->_instances) {
                pid_t pid = [jobs[[FMKeepAlive labelForFolder:instance.folder]] intValue];
                if (pid <= 1 || ![keep isOnForFolder:instance.folder]) continue;
                unsigned long long birth = FMStartTime(pid);
                if (!birth) continue;
                self->_task = [NSTask new];
                self->_agentOwned = YES;
                [instance beginRun:@"keepRunning" agentBirth:birth];
                [self trackUsageFor:instance];
                self->_recoveredPID = pid;
                self->_birth = birth;
                self->_runningFolder = instance.folder;
                self->_stateFile = [instance.path stringByAppendingPathComponent:@"run_state"];
                self->_opened = YES;
                self->_macroState = -1;
                [self->_table reloadData];
                [self refresh];
                break;
            }
        });
    });
}

// A job can restart during a repair, even if it has no PID when the menu opens.
- (BOOL)canChangeInstance:(FMInstance *)instance {
    return instance && ![self selectedRuns] && ![_launcher.keepAlive isOnForFolder:instance.folder];
}

// Whether the selected instance is the one running.
- (BOOL)selectedRuns {
    FMInstance *instance = [self selected];
    return _task && instance && [_runningFolder isEqualToString:instance.folder];
}

// What the running macro is doing, in a word.
- (NSString *)runWord {
    if (_closing) return @"Closing";
    if (!_opened) return @"Launching";
    switch (_macroState) {
        case 0: return @"Stopping";
        case 1: return @"Starting";
        case 2: return @"Running";
        case 4: return @"Reconnecting";
        case 6: return @"Paused";
        default: return @"Opened";
    }
}

// Green while the macro is at rest or running, honey while it's changing or held.
- (BOOL)runSettled {
    return _opened && !_closing && _macroState != 0 && _macroState != 1 && _macroState != 4 && _macroState != 6;
}

- (FMInstance *)instanceInFolder:(NSString *)folder {
    for (FMInstance *instance in _instances) {
        if ([instance.folder isEqualToString:folder]) return instance;
    }
    return nil;
}

- (void)refresh {
    FMInstance *instance = [self selected];
    BOOL running = [self selectedRuns];
    BOOL supported = _launcher.platform != nil;
    if (!supported) {
        _title.stringValue = @"Fuzzy Macro can't run on this Mac";
        _subtitle.stringValue = _launcher.unsupportedReason;
    } else if (!instance) {
        _title.stringValue = @"No instances yet";
        _subtitle.stringValue = @"Install Fuzzy Macro, or add a copy you already have from the + menu.";
    } else {
        _title.stringValue = instance.name;
        NSString *version = instance.version;
        NSString *commit = instance.commit;
        _subtitle.stringValue = !version ? @"Files missing"
            : commit ? [NSString stringWithFormat:@"Version %@, commit %@", version, [commit substringToIndex:7]]
                     : [@"Version " stringByAppendingString:version];
    }
    // Setup, Profiles and Settings cover the instance, and the sidebar's buttons stay off until Setup is done.
    BOOL pages = _remotePage.hidden && _profilesPage.hidden && _settingsPage.hidden;
    BOOL ready = supported && instance && _setup.hidden && pages;
    // With no instances, the Launch button makes one.
    BOOL empty = supported && !instance && _setup.hidden && pages;
    for (NSView *view in _instanceViews) view.hidden = !ready;
    _play.hidden = !ready && !empty;
    _play.title = empty ? @"New Instance" : running ? @"Close" : @"Launch";
    _play.running = running;
    // Launching another instance while one runs asks to close it, so only a closing macro blocks it.
    _play.enabled = !_busy && (empty || (ready && !_closing));
    _changeButton.enabled = ready && !_busy && [self canChangeInstance:instance];
    _moreButton.enabled = ready && !_busy;
    _launcherButton.hidden = !_launcherUpdate;
    if (_launcherUpdate) _launcherButton.title = [@"Update Launcher to " stringByAppendingString:_launcherUpdate.version];
    _launcherButton.enabled = !_busy;
    _migrateButton.hidden = !_existance.count || !_launcher.platform;
    _migrateButton.enabled = !_busy && _setup.hidden;
    for (FMButton *button in _logButtons) button.enabled = ready && !_busy;
    FMRelease *update = ready ? [self updateFor:instance] : nil;
    _updateButton.hidden = !update;
    if (update) _updateButton.title = [@"Update to " stringByAppendingString:update.tag];
    _updateButton.enabled = _changeButton.enabled;
    _addButton.enabled = supported && !_busy && _setup.hidden;
    _profilesButton.enabled = _settingsButton.enabled = supported && _setup.hidden;
    _profilesButton.selected = !_profilesPage.hidden;
    _remoteButton.enabled = supported && instance && _setup.hidden && !_busy;
    _remoteButton.selected = !_remotePage.hidden;
    _pairButton.enabled = _instances.count > 0 && !_busy;
    _settingsButton.selected = !_settingsPage.hidden;
    [_table enumerateAvailableRowViewsUsingBlock:^(FMRowView *row, NSInteger index) { row.muted = !pages; }];
    _profilesPage.busy = _settingsPage.busy = _busy;
    [self showState];
    [self updateStatusItem];
}

// Whether betas count for the instance: it takes them, or it's on one. A letter after the numbers marks a beta,
// like 1.4.1b.
static BOOL FMTakesBetas(FMInstance *instance) {
    NSString *version = instance.version;
    return instance.beta || (version.length && [[NSCharacterSet letterCharacterSet] characterIsMember:[version characterAtIndex:version.length - 1]]);
}

// The newest of the releases that's newer than the instance's version.
static FMRelease *FMNewerRelease(NSArray<FMRelease *> *releases, FMInstance *instance) {
    NSString *version = instance.version;
    if (!version) return nil;
    BOOL beta = FMTakesBetas(instance);
    for (FMRelease *release in releases) {
        if (release.beta && !beta) continue;
        return FMCompareVersions(release.tag, version) == NSOrderedDescending ? release : nil;
    }
    return nil;
}

- (FMRelease *)updateFor:(FMInstance *)instance {
    return FMNewerRelease(_releases, instance);
}

// Looks for new versions quietly, once the window is up. Offline just means no update shows.
- (void)checkForUpdates {
    if (_checking) return;
    _checking = YES;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSArray *releases = [self->_launcher releases:nil];
        [self->_launcher refreshWarnings];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_checking = NO;
            if (releases.count) self->_releases = releases;
            [self refresh];
            [self notifyUpdates];
        });
    });
}

// The state beside the Launch button: the run state of the macro, or the launcher's own work.
- (void)showState {
    FMInstance *instance = [self selected];
    BOOL ready = _launcher.platform && instance && _setup.hidden;
    BOOL running = [self selectedRuns];
    _stateBox.hidden = !(ready || _busy);
    // Without the button, the state takes its place.
    _stateLeading.constant = _play.hidden ? -220 : 20;
    _progress.hidden = !_busy;
    _stateDot.hidden = _busy;
    _detail.hidden = _busy;
    if (_busy) {
        _state.stringValue = _busyMessage ?: @"";
        return;
    }
    NSString *detail = _notice;
    if (running) {
        _state.stringValue = [self runWord];
        _stateDot.layer.backgroundColor = ([self runSettled] ? FMLive : FMHoney).CGColor;
        if (!_opened && !_closing) detail = @"Waiting for its window to open.";
        else if (!detail.length && _usage && !_closing) detail = FMUsageText(_usage);
    } else {
        _state.stringValue = @"Not running";
        _stateDot.layer.backgroundColor = FMIdle.CGColor;
        FMInstance *other = _task ? [self instanceInFolder:_runningFolder] : nil;
        NSString *otherState = [[self runWord] lowercaseString];
        if ([otherState isEqualToString:@"opened"]) otherState = @"open";
        if (!detail.length && other) detail = [NSString stringWithFormat:@"“%@” is %@.", other.name, otherState];
        if (!detail.length && instance.scheduleStart) {
            detail = [NSString stringWithFormat:@"Runs every day from %@ to %@%@.", FMClock(instance.scheduleStart), FMClock(instance.scheduleStop),
                      instance.scheduleUpdate ? @", and updates first" : @""];
        }
    }
    _detail.stringValue = detail ?: @"";
    _detail.hidden = !detail.length;
}

- (void)setStatus:(NSString *)message {
    _notice = message;
    if (!_profilesPage.hidden && message) _profilesPage.note = message;
    [self showState];
}

#pragma mark - Background work

// Runs work off the main thread with the window locked, showing its progress.
- (void)work:(BOOL (^)(FMProgress progress, NSError **error))work done:(void (^)(BOOL ok))done {
    _busy = YES;
    _busyMessage = @"Working…";
    _progress.indeterminate = YES;
    [_progress startAnimation:nil];
    [self refresh];
    FMProgress progress = ^(double fraction, NSString *message) {
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_progress.indeterminate = fraction < 0;
            if (fraction < 0) {
                [self->_progress startAnimation:nil];
            } else {
                [self->_progress stopAnimation:nil];
                self->_progress.doubleValue = fraction * 100;
            }
            self->_busyMessage = message;
            [self showState];
        });
    };
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        NSError *error = nil;
        BOOL ok = work(progress, &error);
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_busy = NO;
            self->_replacingEnvironment = NO;
            [self->_progress stopAnimation:nil];
            [self setStatus:nil];
            if (!ok && error) [self alert:@"Something went wrong" info:error.localizedDescription];
            if (done) done(ok);
            [self reloadSelecting:[self selected].folder];
        });
    });
}

- (void)alert:(NSString *)message info:(NSString *)info {
    NSAlert *alert = FMAlert();
    alert.messageText = message;
    alert.informativeText = info ?: @"";
    [alert beginSheetModalForWindow:self.window completionHandler:nil];
}

#pragma mark - Versions

- (void)withReleases:(void (^)(void))then {
    if (_releases) return then();
    __block NSArray *releases = nil;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        progress(-1, @"Checking for versions");
        releases = [self->_launcher releases:error];
        return releases != nil;
    } done:^(BOOL ok) {
        if (!ok) return;
        if (!releases.count) return [self alert:@"No versions found" info:@"No version of Fuzzy Macro can run on this Mac yet."];
        self->_releases = releases;
        then();
    }];
}

// The version picker's last item, for installing a commit instead of a release.
static NSString *const FMCommitChoice = @"commit";

// A commit id is 7 to 40 hex digits.
static BOOL FMIsCommitHash(NSString *text) {
    NSCharacterSet *notHex = [[NSCharacterSet characterSetWithCharactersInString:@"0123456789abcdefABCDEF"] invertedSet];
    return text.length >= 7 && text.length <= 40 && [text rangeOfCharacterFromSet:notHex].location == NSNotFound;
}

- (NSString *)pickerHash {
    return [_commitField.stringValue stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]].lowercaseString;
}

// The releases, without betas unless Include betas is on, and the instance's own version. With only betas out,
// those show anyway. The last item installs a commit. What was chosen stays chosen while it's listed.
- (void)fillVersions {
    id chosen = _versionPopup.selectedItem.representedObject ?: (_pickerCommit || _pickerOnCommit ? FMCommitChoice : _pickerCurrent);
    [_versionPopup removeAllItems];
    BOOL beta = _betaBox.state == NSControlStateValueOn || [_releases indexOfObjectPassingTest:^BOOL(FMRelease *r, NSUInteger i, BOOL *stop) {
        return !r.beta;
    }] == NSNotFound;
    for (FMRelease *release in _releases) {
        if (release.beta && !beta && ![release.tag isEqualToString:_pickerCurrent]) continue;
        NSString *title = release.beta ? [release.tag stringByAppendingString:@" (beta)"] : release.tag;
        [_versionPopup addItemWithTitle:title];
        _versionPopup.lastItem.representedObject = release.tag;
    }
    [_versionPopup.menu addItem:[NSMenuItem separatorItem]];
    [_versionPopup addItemWithTitle:@"From a commit…"];
    _versionPopup.lastItem.representedObject = FMCommitChoice;
    NSInteger index = chosen ? [_versionPopup indexOfItemWithRepresentedObject:chosen] : -1;
    [_versionPopup selectItemAtIndex:index >= 0 ? index : 0];
}

- (void)betasChanged:(id)sender {
    [self fillVersions];
    [self layoutPicker];
}

// Shows the commit rows in place of Include betas while From a commit is chosen, and fits the alert around what
// shows. Picking a commit from the lists fills in its hash, which can also be typed.
- (void)layoutPicker {
    BOOL commit = [_versionPopup.selectedItem.representedObject isEqual:FMCommitChoice];
    _betaBox.hidden = commit;
    _commitNote.hidden = _commitField.hidden = _branchPopup.hidden = _commitPopup.hidden = !commit;
    if (commit && !_commitPopup.numberOfItems) [self loadCommitsOn:nil];

    CGFloat width = _pickerBox.frame.size.width, height = 0;
    NSMutableArray<NSView *> *shown = [NSMutableArray array];
    for (NSView *view in _pickerBox.subviews) {
        if (view.hidden) continue;
        [shown addObject:view];
        height += view.frame.size.height + (shown.count > 1 ? 8 : 0);
    }
    CGFloat y = height;
    for (NSView *view in shown) {
        y -= view.frame.size.height;
        // Popups draw 2 points inside their frame, so they're widened to line up with the fields.
        BOOL popup = [view isKindOfClass:[NSPopUpButton class]];
        view.frame = NSMakeRect(popup ? -2 : 0, y, popup ? width + 4 : width, view.frame.size.height);
        y -= 8;
    }
    [_pickerBox setFrameSize:NSMakeSize(width, height)];
    [_pickerAlert layout];
    [self validatePicker];
}

- (void)validatePicker {
    id choice = _versionPopup.selectedItem.representedObject;
    _pickerInstall.enabled = [choice isEqual:FMCommitChoice] ? FMIsCommitHash([self pickerHash]) : choice != nil;
}

- (void)commitChosen:(NSPopUpButton *)popup {
    NSString *sha = popup.selectedItem.representedObject;
    if (sha) _commitField.stringValue = sha;
    [self validatePicker];
}

- (void)controlTextDidChange:(NSNotification *)notification {
    [self validatePicker];
}

// Lists a branch's commits, or the first branch's when branch is nil, which also lists the branches. It loads
// in the background while the picker stays open.
- (void)loadCommitsOn:(NSString *)branch {
    NSUInteger load = ++_commitLoad;
    [_commitPopup removeAllItems];
    [_commitPopup addItemWithTitle:@"Loading commits…"];
    _commitPopup.enabled = NO;
    [self validatePicker];
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        NSError *error = nil;
        NSArray *branches = branch ? nil : [self->_launcher branches:&error];
        NSString *name = branch ?: branches.firstObject;
        NSArray *commits = name ? [self->_launcher commitsOnBranch:name error:&error] : nil;
        dispatch_async(dispatch_get_main_queue(), ^{
            if (load != self->_commitLoad || !self->_commitPopup) return;
            if (branches) [self->_branchPopup addItemsWithTitles:branches];
            [self->_commitPopup removeAllItems];
            if (commits.count) [self->_commitPopup addItemWithTitle:@"Choose a commit"];
            for (FMCommit *commit in commits) {
                NSString *summary = commit.summary.length > 44 ? [[commit.summary substringToIndex:43] stringByAppendingString:@"…"] : commit.summary;
                [self->_commitPopup addItemWithTitle:[NSString stringWithFormat:@"%@  %@  %@", [commit.sha substringToIndex:7], commit.date, summary]];
                self->_commitPopup.lastItem.representedObject = commit.sha;
                if (self->_pickerCommit && [commit.sha hasPrefix:self->_pickerCommit]) [self->_commitPopup selectItem:self->_commitPopup.lastItem];
            }
            if (!commits.count) [self->_commitPopup addItemWithTitle:commits ? @"No commits" : @"Couldn't load the commits"];
            self->_commitPopup.enabled = commits.count > 0;
            [self validatePicker];
        });
    });
}

- (void)branchChosen:(NSPopUpButton *)popup {
    [self loadCommitsOn:popup.titleOfSelectedItem];
}

// Shows the version picker for the instance, or for a new one when instance is nil. Returns the chosen tag,
// or a commit's id with *commit set, or nil when cancelled. *beta is whether Include betas was on. With name
// set, it also asks for a name and returns it there. onCommit starts it on From a commit.
- (NSString *)pickVersion:(NSString *)message button:(NSString *)button instance:(FMInstance *)instance
                     name:(NSString **)name onCommit:(BOOL)onCommit commit:(BOOL *)commit beta:(BOOL *)beta {
    NSAlert *alert = FMAlert();
    alert.messageText = message;
    _pickerInstall = [alert addButtonWithTitle:button];
    [alert addButtonWithTitle:@"Cancel"];

    // layoutPicker stacks these top to bottom in this order.
    _pickerBox = [[NSView alloc] initWithFrame:NSMakeRect(0, 0, 340, 0)];
    NSTextField *nameField = nil;
    if (name) {
        nameField = [[NSTextField alloc] initWithFrame:NSMakeRect(0, 0, 340, 24)];
        nameField.placeholderString = @"Name";
        nameField.stringValue = *name;
        [_pickerBox addSubview:nameField];
    }
    _pickerCurrent = instance.version;
    _pickerCommit = instance.commit;
    _pickerOnCommit = onCommit;
    _versionPopup = [[NSPopUpButton alloc] initWithFrame:NSMakeRect(0, 0, 340, 26) pullsDown:NO];
    _versionPopup.target = self;
    _versionPopup.action = @selector(layoutPicker);
    _betaBox = [NSButton checkboxWithTitle:@"Include betas" target:self action:@selector(betasChanged:)];
    _betaBox.frame = NSMakeRect(0, 0, 340, 18);
    _betaBox.state = FMTakesBetas(instance) ? NSControlStateValueOn : NSControlStateValueOff;
    _commitNote = [NSTextField wrappingLabelWithString:@"Commits aren't releases, so they can be unfinished. Your profiles and patterns are kept."];
    _commitNote.font = [NSFont systemFontOfSize:11];
    _commitNote.textColor = [NSColor secondaryLabelColor];
    _commitNote.frame = NSMakeRect(0, 0, 340, 28);
    _commitField = [[NSTextField alloc] initWithFrame:NSMakeRect(0, 0, 340, 24)];
    _commitField.placeholderString = @"Commit hash, or pick one above";
    _commitField.stringValue = _pickerCommit ?: @"";
    _commitField.delegate = self;
    _branchPopup = [[NSPopUpButton alloc] initWithFrame:NSMakeRect(0, 0, 340, 26) pullsDown:NO];
    _branchPopup.target = self;
    _branchPopup.action = @selector(branchChosen:);
    _commitPopup = [[NSPopUpButton alloc] initWithFrame:NSMakeRect(0, 0, 340, 26) pullsDown:NO];
    _commitPopup.target = self;
    _commitPopup.action = @selector(commitChosen:);
    for (NSView *view in @[_versionPopup, _betaBox, _commitNote, _branchPopup, _commitPopup, _commitField]) [_pickerBox addSubview:view];
    [self fillVersions];
    alert.accessoryView = _pickerBox;
    _pickerAlert = alert;
    [self layoutPicker];
    if (nameField) alert.window.initialFirstResponder = nameField;

    NSModalResponse response = [alert runModal];
    id choice = _versionPopup.selectedItem.representedObject;
    BOOL isCommit = [choice isEqual:FMCommitChoice];
    NSString *result = isCommit ? [self pickerHash] : choice;
    BOOL betas = _betaBox.state == NSControlStateValueOn;
    _versionPopup = _branchPopup = _commitPopup = nil;
    _betaBox = nil;
    _commitField = _commitNote = nil;
    _pickerBox = nil;
    _pickerAlert = nil;
    _pickerInstall = nil;
    _pickerCommit = nil;
    if (response != NSAlertFirstButtonReturn || !result) return nil;
    if (name) {
        NSString *typed = [nameField.stringValue stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceCharacterSet]];
        *name = typed.length ? typed : @"Fuzzy Macro";
    }
    *commit = isCommit;
    *beta = betas;
    return result;
}

// Puts what the picker chose into the instance.
- (void)install:(NSString *)choice commit:(BOOL)commit into:(FMInstance *)instance done:(void (^)(BOOL ok))done {
    [self work:^BOOL(FMProgress progress, NSError **error) {
        return commit ? [self->_launcher installCommit:choice into:instance progress:progress error:error]
                      : [self->_launcher installRelease:choice into:instance progress:progress error:error];
    } done:^(BOOL ok) {
        if (ok && commit) [self setStatus:[NSString stringWithFormat:@"Installed commit %@.", [choice substringToIndex:7]]];
        if (done) done(ok);
    }];
}

#pragma mark - Actions

- (void)newInstance:(id)sender {
    [self withReleases:^{
        NSString *name = self->_instances.count ? [NSString stringWithFormat:@"Fuzzy Macro %lu", (unsigned long)self->_instances.count + 1]
                                                : @"Fuzzy Macro";
        BOOL commit = NO, beta = NO;
        NSString *choice = [self pickVersion:@"New Instance" button:@"Create" instance:nil name:&name onCommit:NO commit:&commit beta:&beta];
        if (!choice) return;
        NSError *error = nil;
        FMInstance *instance = [self->_launcher createInstanceNamed:name error:&error];
        if (!instance) return [self alert:@"Couldn't create the instance" info:error.localizedDescription];
        if (beta) {
            instance.beta = YES;
            [instance save];
        }
        [self showInstances];
        [self reloadSelecting:instance.folder];
        [self install:choice commit:commit into:instance done:^(BOOL ok) {
            // Nothing of the user's is in a new instance yet, so a failed one is removed.
            if (!ok) [[NSFileManager defaultManager] removeItemAtPath:instance.path error:nil];
        }];
    }];
}

// Fuzzy Macro folders already on this Mac show up on their own, once each. Setup shows the search.
- (void)findExisting {
    if (_scanning) return;
    _scanning = YES;
    FMProgress progress = ^(double fraction, NSString *message) {
        if (!message.length) return;
        dispatch_async(dispatch_get_main_queue(), ^{ [self->_setup scanProgress:fraction message:message]; });
    };
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSMutableArray *existance = [NSMutableArray array];
        NSArray *found = [self->_launcher findInstallationsWithProgress:progress existance:existance];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_scanning = NO;
            NSArray *added = found.count ? [self->_launcher adoptInstallations:found] : @[];
            NSString *result = [self->_launcher instances].count ? @"Nothing new to add."
                                                                 : @"Didn't find any. Use + in the sidebar to make one.";
            if (added.count) {
                [self reloadSelecting:[self selected].folder ?: [added.firstObject folder]];
                [self setStatus:added.count == 1 ? @"Added the Fuzzy Macro found on this Mac."
                                                 : [NSString stringWithFormat:@"Added %lu Fuzzy Macros found on this Mac.", (unsigned long)added.count]];
                result = [NSString stringWithFormat:@"Added %@ to the sidebar.", [[added valueForKey:@"name"] componentsJoinedByString:@", "]];
            }
            self->_existance = existance;
            if (existance.count) {
                NSString *hint = @"Found Existance Macro. Use Migrate Existance Macro in the sidebar after setup.";
                result = added.count ? [NSString stringWithFormat:@"%@ %@", result, hint] : hint;
            }
            [self refresh];
            [self->_setup scanFinished:result];
        });
    });
}

- (void)showSetup:(id)sender {
    _remotePage.hidden = _profilesPage.hidden = _settingsPage.hidden = YES;
    _setup.hidden = NO;
    [_setup refreshPermissions];
    [self refresh];
    [self findExisting];
}

- (void)finishSetup {
    NSMutableDictionary *settings = [_launcher settings];
    BOOL first = !settings[@"setupDone"];
    settings[@"setupDone"] = @YES;
    [_launcher saveSettings:settings];
    _setup.hidden = YES;
    [self refresh];
    [self pollLog];
    // The search has run by now, so no instances means there's no Fuzzy Macro on this Mac to add.
    if (first && _launcher.platform && !_scanning && !_busy && ![_launcher instances].count) [self offerInstall];
}

- (void)offerInstall {
    NSAlert *alert = FMAlert();
    alert.messageText = @"Install Fuzzy Macro?";
    alert.informativeText = _existance.count
        ? @"The launcher didn't find Fuzzy Macro on this Mac. To bring your Existance Macro data with you, choose Not Now "
           "and use Migrate Existance Macro in the sidebar."
        : @"The launcher didn't find Fuzzy Macro on this Mac. It can install it, or you can choose Not Now and use "
           "Add Existing for a copy you already have.";
    [alert addButtonWithTitle:@"Install"];
    [alert addButtonWithTitle:@"Not Now"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSAlertFirstButtonReturn) return;
        // After the sheet is gone, so the version picker doesn't open over it.
        dispatch_async(dispatch_get_main_queue(), ^{ [self newInstance:nil]; });
    }];
}

- (void)addExisting:(id)sender {
    NSOpenPanel *panel = [NSOpenPanel openPanel];
    panel.canChooseDirectories = YES;
    panel.canChooseFiles = NO;
    panel.message = @"Choose the Fuzzy Macro folder you already have.";
    panel.prompt = @"Add";
    if ([panel runModal] != NSModalResponseOK) return;
    NSError *error = nil;
    FMInstance *instance = [_launcher addInstallationAt:panel.URL.path error:&error];
    if (!instance) return [self alert:@"Couldn't add that folder" info:error.localizedDescription];
    [self showInstances];
    [self reloadSelecting:instance.folder];
}

#pragma mark - Existance Macro

- (void)migrateFound:(id)sender {
    NSString *path = _existance.firstObject;
    if (!path) return;
    NSAlert *alert = FMAlert();
    alert.messageText = @"Migrate your Existance Macro?";
    alert.informativeText = [NSString stringWithFormat:@"%@\n\nThe launcher makes a new Fuzzy Macro instance and copies your profiles, "
                             "patterns, settings and AI models into it. Your Existance Macro folder isn't changed.",
                             path.stringByAbbreviatingWithTildeInPath];
    [alert addButtonWithTitle:@"Continue"];
    [alert addButtonWithTitle:@"Cancel"];
    [alert addButtonWithTitle:@"Don't Suggest This"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        // After the sheet is gone, so the version picker doesn't open over it.
        dispatch_async(dispatch_get_main_queue(), ^{
            if (response == NSAlertFirstButtonReturn) [self migrate:path];
            else if (response == NSAlertThirdButtonReturn) [self forgetExistance:path];
        });
    }];
}

- (void)chooseExistance:(id)sender {
    NSOpenPanel *panel = [NSOpenPanel openPanel];
    panel.canChooseDirectories = YES;
    panel.canChooseFiles = NO;
    panel.message = @"Choose your Existance Macro folder. Its profiles, patterns, settings and AI models are copied, "
                     "and the folder isn't changed.";
    panel.prompt = @"Migrate";
    if (_existance.count) panel.directoryURL = [NSURL fileURLWithPath:_existance.firstObject.stringByDeletingLastPathComponent];
    if ([panel runModal] != NSModalResponseOK) return;
    if (![_launcher isExistanceMacro:panel.URL.path]) {
        return [self alert:@"Couldn't migrate that folder"
                      info:@"That folder doesn't have Existance Macro in it. Pick the folder that holds e_macro.command."];
    }
    [self migrate:panel.URL.path.stringByResolvingSymlinksInPath];
}

- (void)forgetExistance:(NSString *)path {
    [_launcher ignoreExistance:path];
    NSMutableArray *rest = [_existance mutableCopy];
    [rest removeObject:path];
    _existance = rest;
    [self refresh];
}

- (void)migrate:(NSString *)path {
    [self withReleases:^{
        NSString *name = @"Fuzzy Macro";
        for (int n = 2; [[self->_instances valueForKey:@"name"] containsObject:name]; n++) name = [NSString stringWithFormat:@"Fuzzy Macro %d", n];
        BOOL commit = NO, beta = NO;
        NSString *choice = [self pickVersion:@"Migrate Existance Macro" button:@"Migrate" instance:nil name:&name onCommit:NO commit:&commit beta:&beta];
        if (!choice) return;
        NSError *error = nil;
        FMInstance *instance = [self->_launcher createInstanceNamed:name error:&error];
        if (!instance) return [self alert:@"Couldn't create the instance" info:error.localizedDescription];
        if (beta) {
            instance.beta = YES;
            [instance save];
        }
        [self showInstances];
        [self reloadSelecting:instance.folder];
        [self work:^BOOL(FMProgress progress, NSError **failure) {
            // The data goes in first, so the install treats it as the user's own and keeps it.
            if (![self->_launcher copyExistanceData:path into:instance progress:progress error:failure]) return NO;
            BOOL installed = commit ? [self->_launcher installCommit:choice into:instance progress:progress error:failure]
                                    : [self->_launcher installRelease:choice into:instance progress:progress error:failure];
            return installed && [self->_launcher copyExistanceModels:path into:instance progress:progress error:failure];
        } done:^(BOOL ok) {
            // Only copies are in it, so a failed one is removed.
            if (!ok) return (void)[[NSFileManager defaultManager] removeItemAtPath:instance.path error:nil];
            [self forgetExistance:path];
            [self setStatus:@"Migrated your Existance Macro."];
            [self offerToRemoveExistanceEnvironment];
        }];
    }];
}

// Existance's Python environment. Fuzzy Macro doesn't use it.
- (void)offerToRemoveExistanceEnvironment {
    NSString *environment = [NSHomeDirectory() stringByAppendingPathComponent:@"bss-macro-env"];
    if (![[NSFileManager defaultManager] fileExistsAtPath:environment]) return;
    NSAlert *alert = FMAlert();
    alert.messageText = @"Remove the Existance Macro environment?";
    alert.informativeText = @"Fuzzy Macro doesn't use bss-macro-env in your home folder. Keep it if you still want to run Existance Macro.";
    [alert addButtonWithTitle:@"Keep"];
    [alert addButtonWithTitle:@"Move to Trash"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSAlertSecondButtonReturn) return;
        NSError *error = nil;
        if (![[NSFileManager defaultManager] trashItemAtURL:[NSURL fileURLWithPath:environment] resultingItemURL:nil error:&error]) {
            dispatch_async(dispatch_get_main_queue(), ^{ [self alert:@"Couldn't remove it" info:error.localizedDescription]; });
        }
    }];
}

- (void)showAddMenu:(NSButton *)sender {
    NSMenu *menu = [NSMenu new];
    [menu addItemWithTitle:@"New Instance…" action:@selector(newInstance:) keyEquivalent:@""].target = self;
    [menu addItemWithTitle:@"Add Existing…" action:@selector(addExisting:) keyEquivalent:@""].target = self;
    [menu addItemWithTitle:@"Restore a Backup…" action:@selector(restoreBackup:) keyEquivalent:@""].target = self;
    [menu addItemWithTitle:@"Migrate Existance Macro…" action:@selector(chooseExistance:) keyEquivalent:@""].target = self;
    [menu popUpMenuPositioningItem:nil atLocation:NSMakePoint(0, NSHeight(sender.bounds) + 4) inView:sender];
}

- (void)play:(id)sender {
    FMInstance *instance = [self selected];
    if (!_remotePage.hidden || !_profilesPage.hidden || !_settingsPage.hidden || _play.hidden) return;
    if (!instance) return [self newInstance:nil];
    if (_task && [_runningFolder isEqualToString:instance.folder]) return [self stop];
    // The macro won't start without its permissions, so Setup comes first.
    if (!_setup.ready) return [self showSetup:nil];
    _startReason = nil;
    void (^go)(void) = ^{
        if (self->_task) {
            return [self closeRunningMacro:@"Close and Launch" reason:@"Only one Fuzzy Macro can run at a time."
                                      then:^{ [self launch:instance autostart:NO unattended:NO]; }];
        }
        [self launch:instance autostart:NO unattended:NO];
    };
    NSDictionary *warning = [_launcher warningForVersion:instance.version];
    if (!warning) return go();
    NSAlert *alert = FMAlert();
    alert.messageText = warning[@"title"];
    alert.informativeText = warning[@"message"];
    [alert addButtonWithTitle:@"Change Version"];
    [alert addButtonWithTitle:@"Launch Anyway"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response == NSAlertFirstButtonReturn) [self changeVersion:nil];
        else go();
    }];
}

// Asks to close the macro that's running, then runs then once it has.
- (void)closeRunningMacro:(NSString *)button reason:(NSString *)reason then:(void (^)(void))then {
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Close “%@”?", [self instanceInFolder:_runningFolder].name ?: @"Fuzzy Macro"];
    alert.informativeText = reason;
    [alert addButtonWithTitle:button];
    [alert addButtonWithTitle:@"Cancel"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSAlertFirstButtonReturn) return;
        if (!self->_task) return then();
        self->_afterClose = then;
        [self stop];
    }];
}

// autostart has the macro start once it's open, instead of waiting for Start. Unattended launches come from a
// schedule, a restart or a link, with nobody there to answer the Chrome warning, so they skip it.
- (void)launch:(FMInstance *)instance autostart:(BOOL)autostart unattended:(BOOL)unattended {
    _restartToken++;
    __block NSString *python = nil, *addon = nil;
    BOOL sync = [self syncingProfiles];
    [self work:^BOOL(FMProgress progress, NSError **error) {
        if (sync) [self->_launcher syncProfilesSkipping:nil];
        NSString *found = nil;
        python = [self->_launcher pythonFor:instance replaceEnvironment:NO addonPath:&found progress:progress error:error];
        addon = found;
        return python != nil;
    } done:^(BOOL ok) {
        if (!ok && unattended) [self notify:[NSString stringWithFormat:@"“%@” didn't start", instance.name] body:@"The launcher shows what went wrong."];
        if (!ok) return;
        if (unattended || !FMChromeBlocked()) return [self start:instance python:python addon:addon autostart:autostart];
        NSAlert *alert = FMAlert();
        alert.messageText = @"Allow Google Chrome for the launcher";
        alert.informativeText = @"macOS is blocking this app from Google Chrome's files, so Fuzzy Macro can't open its window. "
                                 "In System Settings, go to Privacy & Security, then Files & Folders. Under Fuzzy Macro Launcher, turn on Google Chrome.";
        [alert addButtonWithTitle:@"Open System Settings"];
        [alert addButtonWithTitle:@"Launch Anyway"];
        [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
            if (response == NSAlertFirstButtonReturn) {
                [[NSWorkspace sharedWorkspace] openURL:[NSURL URLWithString:@"x-apple.systempreferences:com.apple.preference.security?Privacy_FilesAndFolders"]];
            } else {
                [self start:instance python:python addon:addon autostart:NO];
            }
        }];
    }];
}

- (void)start:(FMInstance *)instance python:(NSString *)python addon:(NSString *)addon autostart:(BOOL)autostart {
    FMUseSRGBDisplay();
    FMUseABCKeyboard();
    [[NSFileManager defaultManager] createFileAtPath:instance.logPath contents:nil attributes:nil];
    // Appending keeps the macro's next lines at the start of the log after Clear empties it.
    int logFile = open(instance.logPath.fileSystemRepresentation, O_WRONLY | O_APPEND);
    NSFileHandle *log = [[NSFileHandle alloc] initWithFileDescriptor:logFile closeOnDealloc:YES];
    NSTask *task = [NSTask new];
    task.launchPath = python;
    // -s leaves out packages the user installed for their own Python, so only the runtime's load.
    BOOL launcherWindow = [_launcher boolSetting:@"launcherWindow" fallback:NO];
    NSString *bridge = launcherWindow ? @"import os; runpy.run_path(os.environ['FUZZY_WINDOW_SCRIPT']); " : @"";
    task.arguments = @[@"-s", @"-c", [NSString stringWithFormat:@"import importlib.util,runpy; %@ importlib.util.find_spec('fuzzy_remote') and __import__('fuzzy_remote').attach(); runpy.run_path('main.py',run_name='__main__')", bridge]];
    task.currentDirectoryPath = [instance.macroPath stringByAppendingPathComponent:@"src"];
    NSMutableDictionary *environment = [[NSProcessInfo processInfo].environment mutableCopy];
    environment[@"PYTHONUNBUFFERED"] = @"1";
    if (launcherWindow) {
        environment[@"FUZZY_WINDOW_SCRIPT"] = [NSBundle.mainBundle.resourcePath stringByAppendingPathComponent:@"window/launch.py"];
        environment[@"FUZZY_WINDOW_ROOT"] = [_launcher.root stringByAppendingPathComponent:@"window"];
    }
    if (addon) environment[@"PYTHONPATH"] = addon;
    // The macro writes its run state here as it changes.
    _stateFile = [instance.path stringByAppendingPathComponent:@"run_state"];
    [[NSFileManager defaultManager] removeItemAtPath:_stateFile error:nil];
    environment[@"FUZZY_RUN_STATE_FILE"] = _stateFile;
    // Versions that know it start the macro once it's open. Older ones ignore it.
    if (autostart) environment[@"FUZZY_AUTOSTART"] = @"1";
    task.environment = environment;
    task.standardOutput = log;
    task.standardError = log;
    __weak FMWindowController *weakSelf = self;
    task.terminationHandler = ^(NSTask *ended) {
        dispatch_async(dispatch_get_main_queue(), ^{ [weakSelf macroEnded:ended]; });
    };
    @try {
        [task launch];
    } @catch (NSException *exception) {
        return [self alert:@"Fuzzy Macro couldn't start" info:exception.reason];
    }
    _task = task;
    _birth = FMStartTime(task.processIdentifier);
    [NSUserDefaults.standardUserDefaults setObject:@{@"pid":@(task.processIdentifier), @"birth":@(_birth), @"folder":instance.folder} forKey:@"macroProcess"];
    _runningFolder = instance.folder;
    [instance beginRun:_startReason agentBirth:0];
    _startReason = nil;
    _opened = NO;
    _notice = nil;
    _macroState = -1;
    _usage = nil;
    [self trackUsageFor:instance];
    [self reloadSelecting:instance.folder];
}

- (void)stop {
    NSTask *task = _task;
    if (_closing) return;
    _closing = YES;
    _restartToken++;
    [self reloadSelecting:[self selected].folder];
    if (_agentOwned) {
        NSError *error = nil;
        if (![_launcher.keepAlive unloadFolder:_runningFolder error:&error]) {
            _closing = NO;
            _afterClose = nil;
            [self refresh];
            [self alert:@"Couldn’t close Fuzzy Macro" info:error.localizedDescription];
        }
        return;
    }
    if (_recoveredPID) {
        if (FMStartTime(_recoveredPID) == _birth) kill(_recoveredPID, SIGTERM);
        return;
    }
    [task terminate];
    // The macro releases held keys before it exits. Force it after 10 seconds.
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 10 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{
        if (task.running) kill(task.processIdentifier, SIGKILL);
    });
}

- (void)macroEnded:(NSTask *)task {
    if (task != _task) return;
    FMInstance *instance = [self instanceInFolder:_runningFolder];
    // A macro that got its window open and then failed can be started again. One that never opened would
    // only fail the same way.
    BOOL opened = _opened, closing = _closing;
    NSString *stopReason = _stopReason;
    _stopReason = nil;
    // Started or running, so it's started again the same way.
    BOOL wasRunning = _macroState == 1 || _macroState == 2 || _macroState == 4 || _macroState == 6;
    _task = nil;
    _runningFolder = nil;
    _opened = _closing = NO;
    _macroState = -1;
    _usage = nil;
    [NSUserDefaults.standardUserDefaults removeObjectForKey:@"macroProcess"];
    BOOL recovered = _recoveredPID != 0;
    _recoveredPID = 0;
    _agentOwned = NO;
    BOOL clean = recovered || task.terminationStatus == 0 || task.terminationReason == NSTaskTerminationReasonUncaughtSignal;
    _notice = clean ? nil : @"Stopped with an error. The log shows what happened.";
    [instance endRun:!clean ? @"error" : closing ? (stopReason ?: @"closed") : @"exited"];
    if (!clean && !closing && instance) [self crashed:instance opened:opened running:wasRunning];
    [self reloadSelecting:[self selected].folder];
    [self syncProfiles];
    void (^then)(void) = _afterClose;
    _afterClose = nil;
    if (then) then();
}

// Starts the macro again after it stopped with an error, up to 3 times an hour, when Settings allows it.
- (void)crashed:(FMInstance *)instance opened:(BOOL)opened running:(BOOL)running {
    NSString *title = [NSString stringWithFormat:@"“%@” stopped with an error", instance.name];
    NSDate *hourAgo = [NSDate dateWithTimeIntervalSinceNow:-3600];
    [_crashes filterUsingPredicate:[NSPredicate predicateWithFormat:@"self > %@", hourAgo]];
    if (![_launcher boolSetting:@"restartOnCrash" fallback:YES] || !opened) {
        return [self notify:title body:@"The log shows what happened."];
    }
    if (_crashes.count >= 3) {
        _notice = @"Stopped with an error 3 times in an hour, so it wasn't started again. The log shows what happened.";
        return [self notify:title body:@"It stopped 3 times in an hour, so it wasn't started again."];
    }
    [_crashes addObject:[NSDate date]];
    _notice = @"Stopped with an error. Starting it again in 10 seconds.";
    [self notify:title body:@"Starting it again in 10 seconds."];
    NSUInteger token = ++_restartToken;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 10 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{
        if (token != self->_restartToken || self->_task || self->_busy) return;
        FMInstance *again = [self instanceInFolder:instance.folder];
        self->_startReason = @"restart";
        if (again) [self launch:again autostart:running unattended:YES];
    });
}

- (BOOL)stayOpen {
    return [_launcher boolSetting:@"stayOpen" fallback:NO];
}

- (void)runInMenuBar {
    _menuBarOnly = YES;
    [self updateDockIcon];
}

// While Fuzzy Macro's launcher window is open, its Dock icon stands in for the launcher's.
- (void)updateDockIcon {
    BOOL hidden = _menuBarOnly;
    for (NSRunningApplication *app in [NSRunningApplication runningApplicationsWithBundleIdentifier:FMMacroWindowIdentifier]) {
        if (!app.terminated) hidden = YES;
    }
    NSApplicationActivationPolicy policy = hidden ? NSApplicationActivationPolicyAccessory : NSApplicationActivationPolicyRegular;
    if (NSApp.activationPolicy != policy) [NSApp setActivationPolicy:policy];
    [self updateStatusItem];
}

- (void)appsChanged:(NSNotification *)notification {
    NSRunningApplication *app = notification.userInfo[NSWorkspaceApplicationKey];
    if ([app.bundleIdentifier isEqualToString:FMMacroWindowIdentifier]) [self updateDockIcon];
}

// Closing the window with Stay open in the background on leaves the launcher in the menu bar.
- (void)windowWillClose:(NSNotification *)notification {
    if (![self stayOpen] || _updatingLauncher) return;
    [self runInMenuBar];
}

- (void)showWindow:(id)sender {
    _menuBarOnly = NO;
    [self updateDockIcon];
    [super showWindow:sender];
}

- (BOOL)shouldQuit {
    if (!_task || _updatingLauncher) return YES;
    NSAlert *alert = FMAlert();
    alert.messageText = @"Fuzzy Macro is still running";
    alert.informativeText = @"It keeps running after the launcher quits.";
    [alert addButtonWithTitle:@"Quit"];
    [alert addButtonWithTitle:@"Cancel"];
    return [alert runModal] == NSAlertFirstButtonReturn;
}

- (void)changeVersion:(id)sender {
    if ([self canChangeInstance:[self selected]]) [self pickVersionOnCommit:NO];
}

- (void)updateFromCommit:(id)sender {
    [self pickVersionOnCommit:YES];
}

- (void)pickVersionOnCommit:(BOOL)onCommit {
    FMInstance *instance = [self selected];
    [self withReleases:^{
        BOOL commit = NO, beta = NO;
        NSString *message = onCommit ? [NSString stringWithFormat:@"Update “%@” from a commit", instance.name]
                                     : [NSString stringWithFormat:@"Change the version of “%@”", instance.name];
        NSString *choice = [self pickVersion:message button:@"Install" instance:instance name:NULL onCommit:onCommit
                                      commit:&commit beta:&beta];
        if (!choice) return;
        instance.beta = beta;
        [instance save];
        [self install:choice commit:commit into:instance done:nil];
    }];
}

// Two repairs: the instance's own files, or the Python environment all instances share.
- (void)repair:(id)sender {
    FMInstance *instance = [self selected];
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Repair “%@”", instance.name];
    alert.informativeText = @"Repair Install puts this version's files back, the way an update does. Your profiles and patterns are kept.\n\n"
                             "Repair Environment replaces fuzzy-macro-env in your home folder, the Python environment every copy of "
                             "Fuzzy Macro uses. The old one goes to the Trash.";
    [alert addButtonWithTitle:@"Repair Install"];
    NSButton *environment = [alert addButtonWithTitle:@"Repair Environment"];
    for (FMInstance *other in _instances) {
        if ([_launcher.keepAlive isOnForFolder:other.folder]) {
            environment.enabled = NO;
            alert.informativeText = [alert.informativeText stringByAppendingString:@"\n\nTurn off Keep Running for all instances before repairing the shared environment."];
            break;
        }
    }
    [alert addButtonWithTitle:@"Cancel"];
    NSModalResponse response = [alert runModal];
    if (response == NSAlertFirstButtonReturn) {
        [self repairInstall:instance];
    } else if (response == NSAlertSecondButtonReturn && _task) {
        [self closeRunningMacro:@"Close and Repair" reason:@"Every copy of Fuzzy Macro uses the Python environment Repair Environment replaces."
                           then:^{ [self repairEnvironment:instance]; }];
    } else if (response == NSAlertSecondButtonReturn) {
        [self repairEnvironment:instance];
    }
}

- (void)update:(id)sender {
    FMInstance *instance = [self selected];
    FMRelease *release = [self updateFor:instance];
    if (!release) return;
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Update “%@” to %@?", instance.name, release.tag];
    alert.informativeText = [NSString stringWithFormat:@"It's on %@ now.%@ Your profiles and patterns are kept.%@",
                             instance.version, release.beta ? @" This is a beta." : @"",
                             release.notes.length ? @"\n\nWhat's new:" : @""];
    if (release.notes.length) alert.accessoryView = FMNotes(release.notes);
    [alert addButtonWithTitle:@"Update"];
    [alert addButtonWithTitle:@"Cancel"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSAlertFirstButtonReturn) return;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            return [self->_launcher installRelease:release.tag into:instance progress:progress error:error];
        } done:^(BOOL ok) {
            if (ok) [self setStatus:[NSString stringWithFormat:@"Updated to %@.", release.tag]];
        }];
    }];
}

- (void)repairInstall:(FMInstance *)instance {
    [self work:^BOOL(FMProgress progress, NSError **error) {
        NSString *commit = instance.commit;
        if (commit) return [self->_launcher installCommit:commit into:instance progress:progress error:error];
        NSString *version = instance.version;
        if (!version) {
            if (error) *error = [NSError errorWithDomain:@"FuzzyMacroLauncher" code:1 userInfo:@{
                NSLocalizedDescriptionKey: @"Can't tell which version this instance has. Use Change Version to install one."}];
            return NO;
        }
        return [self->_launcher installRelease:version into:instance progress:progress error:error];
    } done:^(BOOL ok) {
        if (ok) [self setStatus:@"Install repaired."];
    }];
}

- (void)repairEnvironment:(FMInstance *)instance {
    [self work:^BOOL(FMProgress progress, NSError **error) {
        return [self->_launcher pythonFor:instance replaceEnvironment:YES addonPath:NULL progress:progress error:error] != nil;
    } done:^(BOOL ok) {
        if (ok) [self setStatus:@"Environment repaired."];
    }];
}

// After the launcher updated: brings the Python environment it installed up to date, once nothing else is going
// on. When it can't, the next start tries again.
- (void)updateEnvironments {
    // A dialog over the window could start something else meanwhile.
    if (!_environmentsPending || _busy || _task || self.window.attachedSheet || NSApp.modalWindow) return;
    // A macro that stopped with an error is started again first.
    if (_crashes.count && -[_crashes.lastObject timeIntervalSinceNow] < 15) return;
    _environmentsPending = NO;
    _updatingEnvironments = YES;
    __block BOOL changed = NO;
    __block NSError *problem = nil;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        BOOL replaced = NO;
        NSError *failure = nil;
        if (![self->_launcher updateEnvironmentsChanged:&replaced progress:progress error:&failure]) problem = failure ?: FMError(@"Something went wrong.");
        changed = replaced;
        return YES;
    } done:^(BOOL ok) {
        self->_updatingEnvironments = NO;
        BOOL broken = problem.code == FMBrokenEnvironment && [problem.domain isEqualToString:@"FuzzyMacroLauncher"];
        if (!problem || broken) [self->_launcher setEnvironmentsUpdated];
        if (broken) [self setStatus:problem.localizedDescription];
        else if (problem) [self setStatus:[@"The Python environment wasn't updated. " stringByAppendingString:problem.localizedDescription]];
        else if (changed) [self setStatus:@"Updated the Python environment."];
    }];
}

// The Remote bridge runs from the Python environment, so it can't be open while that's replaced.
- (void)stopRemoteMonitor {
    _replacingEnvironment = YES;
    if (_remoteMonitor.running) [_remoteMonitor terminate];
}

// The whole log file, not just the end the window shows.
- (void)copyLog:(id)sender {
    NSData *data = [NSData dataWithContentsOfFile:[self selected].logPath];
    NSString *text = data.length ? [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding] : nil;
    if (!text) return [self alert:@"Nothing to copy" info:@"The log is empty. Launch Fuzzy Macro first."];
    [[NSPasteboard generalPasteboard] clearContents];
    [[NSPasteboard generalPasteboard] setString:text forType:NSPasteboardTypeString];
    _copyButton.icon = @"check";
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 1.5 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{ self->_copyButton.icon = @"copy"; });
}

- (void)clearLog:(id)sender {
    FMInstance *instance = [self selected];
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Clear the log of “%@”?", instance.name];
    alert.informativeText = @"This empties the log. Copy or save it first if you want to keep it.";
    [alert addButtonWithTitle:@"Clear"];
    [alert addButtonWithTitle:@"Cancel"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSAlertFirstButtonReturn) return;
        NSFileHandle *file = [NSFileHandle fileHandleForWritingAtPath:instance.logPath];
        [file truncateFileAtOffset:0];
        [file closeFile];
        [self pollLog];
    }];
}

- (void)saveLog:(id)sender {
    FMInstance *instance = [self selected];
    if (![[NSFileManager defaultManager] fileExistsAtPath:instance.logPath]) {
        return [self alert:@"Nothing to save" info:@"There's no log yet. Launch Fuzzy Macro first."];
    }
    NSSavePanel *panel = [NSSavePanel savePanel];
    panel.nameFieldStringValue = [instance.name stringByAppendingString:@" log.txt"];
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSModalResponseOK) return;
        NSError *error = nil;
        [[NSFileManager defaultManager] removeItemAtURL:panel.URL error:nil];
        if (![[NSFileManager defaultManager] copyItemAtPath:instance.logPath toPath:panel.URL.path error:&error]) {
            [self alert:@"Couldn't save the log" info:error.localizedDescription];
        }
    }];
}

// A zip for support with the profile, log and system info, which works even when the macro won't start.
- (void)exportDebug:(id)sender {
    FMInstance *instance = [self selected];
    // The CPU and memory use of this instance's last run, when the launcher measured one.
    NSString *usage = nil;
    if ([_usageFolder isEqualToString:instance.folder] && _usageRows.count) {
        usage = [@"time,cpu_percent,memory_mb\n" stringByAppendingString:[_usageRows componentsJoinedByString:@""]];
    }
    NSSavePanel *panel = [NSSavePanel savePanel];
    panel.nameFieldStringValue = [NSString stringWithFormat:@"fuzzy_debug_%d.zip", (int)[NSDate date].timeIntervalSince1970];
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSModalResponseOK) return;
        NSURL *url = panel.URL;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            progress(-1, @"Exporting debug folder");
            return [self->_launcher exportDebugFor:instance to:url.path usage:usage error:error];
        } done:^(BOOL ok) {
            if (!ok) return;
            [[NSWorkspace sharedWorkspace] activateFileViewerSelectingURLs:@[url]];
            [self setStatus:@"Saved the debug folder."];
        }];
    }];
}

- (void)openFolder:(id)sender {
    [[NSWorkspace sharedWorkspace] openFile:[self selected].macroPath];
}

- (void)openRemoteDashboard:(id)sender {
    [[NSWorkspace sharedWorkspace] openURL:[NSURL URLWithString:@"https://dashboard.fuzzymacro.com/"]];
}

- (NSArray *)remoteKeys {
    return @[@"controls", @"stream", @"reports", @"activity", @"shareReports", @"fullConfig"];
}

- (NSString *)remoteAccessPath {
    return [[_launcher.root stringByAppendingPathComponent:@"instances"] stringByAppendingPathComponent:@"remote-access.json"];
}

- (void)showRemote:(id)sender {
    if (![self selected]) return;
    _profilesPage.hidden = _settingsPage.hidden = YES;
    _remotePage.hidden = NO;
    NSData *data = [NSData dataWithContentsOfFile:self.remoteAccessPath];
    NSDictionary *policy = data ? [NSJSONSerialization JSONObjectWithData:data options:0 error:nil] : nil;
    if (![policy isKindOfClass:NSDictionary.class]) policy = nil;
    NSArray *keys = self.remoteKeys;
    for (NSUInteger i = 0; i < keys.count; i++)
        _permissions[i].state = (data ? [policy[keys[i]] boolValue] : i < 3) ? NSControlStateValueOn : NSControlStateValueOff;
    _viewerIDs.stringValue = [policy[@"viewers"] isKindOfClass:NSArray.class] ? [policy[@"viewers"] componentsJoinedByString:@", "] : @"";
    _remoteNote.stringValue = [self selectedRuns] ? @"Pairing and access apply to every instance on this computer, including running ones." : @"Pairing and access apply to every instance on this computer. Revoke a computer from Devices on the dashboard.";
    [self refresh];
}

- (void)saveRemote:(id)sender {
    NSMutableArray *ids = [NSMutableArray array];
    for (NSString *part in [_viewerIDs.stringValue componentsSeparatedByString:@","]) {
        NSString *value = [part stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
        if (!value.length || [ids containsObject:value]) continue;
        if (ids.count >= 5 || ![[NSPredicate predicateWithFormat:@"SELF MATCHES '[0-9]{15,22}'"] evaluateWithObject:value]) {
            _remoteNote.stringValue = @"Enter up to five numeric Discord user IDs, 15–22 digits each.";
            return;
        }
        [ids addObject:value];
    }
    NSMutableDictionary *policy = [@{@"viewers":ids} mutableCopy];
    NSArray *keys = self.remoteKeys;
    for (NSUInteger i = 0; i < keys.count; i++) policy[keys[i]] = [NSNumber numberWithBool:_permissions[i].state == NSControlStateValueOn];
    NSData *data = [NSJSONSerialization dataWithJSONObject:policy options:0 error:nil];
    _remoteNote.stringValue = [data writeToFile:self.remoteAccessPath atomically:YES] ? @"Access saved." : @"Could not save access.";
}

- (void)pairRemote:(id)sender {
    FMInstance *instance = [self selected] ?: _instances.firstObject;
    if (!instance) return;
    NSAlert *alert = FMAlert();
    alert.messageText = @"Pair this computer";
    alert.informativeText = @"Sign in and choose Pair computer. Only use a code from your own dashboard. Every instance on this computer will appear on the dashboard. Pairing again replaces this computer’s previous key.";
    [alert addButtonWithTitle:@"Pair"];
    [alert addButtonWithTitle:@"Cancel"];
    NSView *form = [[NSView alloc] initWithFrame:NSMakeRect(0, 0, 350, 104)];
    FMButton *open = [[FMButton alloc] initWithTitle:@"Open Dashboard" style:FMButtonQuiet target:self action:@selector(openRemoteDashboard:)];
    open.frame = NSMakeRect(0, 68, 175, 36);
    [form addSubview:open];
    NSSecureTextField *code = [[NSSecureTextField alloc] initWithFrame:NSMakeRect(0, 6, 350, 26)];
    for (NSTextField *field in @[code]) {
        NSString *title = @"Pairing code";
        NSTextField *label = [NSTextField labelWithString:title];
        label.frame = NSMakeRect(0, NSMaxY(field.frame) + 4, 350, 20);
        [form addSubview:label];
        field.accessibilityLabel = title;
        [form addSubview:field];
    }
    alert.accessoryView = form;
    [alert layout];
    alert.window.initialFirstResponder = code;
    NSCharacterSet *space = NSCharacterSet.whitespaceAndNewlineCharacterSet;
    while ([alert runModal] == NSAlertFirstButtonReturn) {
        NSString *token = [code.stringValue stringByTrimmingCharactersInSet:space];
        if (token.length != 32) {
            alert.informativeText = @"Enter the 32-character pairing code.";
            continue;
        }
        NSData *input = [NSJSONSerialization dataWithJSONObject:@{@"code":token} options:0 error:nil];
        [self work:^BOOL(FMProgress progress, NSError **error) {
            NSString *python = [self->_launcher pythonFor:instance replaceEnvironment:NO addonPath:NULL progress:progress error:error];
            if (!python) return NO;
            progress(-1, @"Pairing Remote…");
            NSTask *task = [NSTask new];
            task.launchPath = python;
            task.arguments = @[@"-I", @"-m", @"fuzzy_remote", @"--launcher-pair", [self->_launcher.root stringByAppendingPathComponent:@"instances"]];
            NSPipe *request = [NSPipe pipe], *response = [NSPipe pipe];
            task.standardInput = request;
            task.standardOutput = response;
            task.standardError = NSFileHandle.fileHandleWithNullDevice;
            NSString *message = nil;
            @try {
                [task launch];
                [request.fileHandleForWriting writeData:input];
                [request.fileHandleForWriting closeFile];
                NSData *result = [response.fileHandleForReading readDataToEndOfFile];
                [task waitUntilExit];
                if (task.terminationStatus == 0) return YES;
                message = [[NSString alloc] initWithData:result encoding:NSUTF8StringEncoding];
            } @catch (NSException *exception) {
                [request.fileHandleForWriting closeFile];
            }
            if (error) *error = [NSError errorWithDomain:@"Remote" code:1 userInfo:@{NSLocalizedDescriptionKey:message.length ? message : @"Could not pair Remote. Check Keychain access and try again."}];
            return NO;
        } done:^(BOOL ok) {
            if (ok) self->_remoteNote.stringValue = @"Computer paired. Its instances appear on the dashboard.";
        }];
        return;
    }
}

- (void)rename:(id)sender {
    FMInstance *instance = [self selected];
    NSAlert *alert = FMAlert();
    alert.messageText = @"Rename Instance";
    [alert addButtonWithTitle:@"Rename"];
    [alert addButtonWithTitle:@"Cancel"];
    NSTextField *field = [[NSTextField alloc] initWithFrame:NSMakeRect(0, 0, 300, 24)];
    field.stringValue = instance.name;
    alert.accessoryView = field;
    [alert layout];
    alert.window.initialFirstResponder = field;
    if ([alert runModal] != NSAlertFirstButtonReturn) return;
    NSString *name = [field.stringValue stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceCharacterSet]];
    if (name.length) [_launcher renameInstance:instance to:name error:nil];
    [self reloadSelecting:instance.folder];
}

- (void)delete:(id)sender {
    FMInstance *instance = [self selected];
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"%@ “%@”?", instance.externalPath ? @"Remove" : @"Delete", instance.name];
    alert.informativeText = instance.externalPath ? @"The launcher stops listing it. Your Fuzzy Macro folder stays where it is."
                                                  : @"Its files, profiles and settings move to the Trash.";
    [alert addButtonWithTitle:instance.externalPath ? @"Remove" : @"Move to Trash"];
    [alert addButtonWithTitle:@"Cancel"];
    if ([alert runModal] != NSAlertFirstButtonReturn) return;
    NSError *error = nil;
    if (![_launcher trashInstance:instance error:&error]) [self alert:@"Couldn't delete the instance" info:error.localizedDescription];
    [self reloadSelecting:nil];
}

// A launch agent starts the macro at login and again within a minute after it crashes, until this is turned off.
- (void)keepRunning:(id)sender {
    FMInstance *instance = [self selected];
    BOOL on = [_launcher.keepAlive isOnForFolder:instance.folder];
    NSAlert *alert = FMAlert();
    if (on) {
        alert.messageText = [NSString stringWithFormat:@"Stop Keeping “%@” Running?", instance.name];
        alert.informativeText = @"Fuzzy Macro no longer starts when you log in or after it crashes. The copy the launch agent started closes now. "
                                  "Its log stays in ~/Library/Logs/FuzzyMacro.";
        [alert addButtonWithTitle:@"Stop Keeping It Running"];
    } else {
        alert.messageText = [NSString stringWithFormat:@"Keep “%@” Running?", instance.name];
        alert.informativeText = @"Fuzzy Macro starts now, when you log in, and again within a minute after it crashes. A normal close, such as "
                                  "Discord's /close, is not undone; the macro then starts again at your next login.\n\n"
                                  "The copy that starts now closes any Fuzzy Macro that is already running, including one the launcher started. "
                                  "macOS may ask again for Accessibility and Screen Recording permission the first time it starts this way.\n\n"
                                  "Its output is saved to ~/Library/Logs/FuzzyMacro/. Turn this off again to stop it.";
        [alert addButtonWithTitle:@"Keep It Running"];
    }
    [alert addButtonWithTitle:@"Cancel"];
    if ([alert runModal] != NSAlertFirstButtonReturn) return;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        progress(-1, on ? @"Turning Keep Running off" : @"Turning Keep Running on");
        return on ? [self->_launcher.keepAlive turnOffForFolder:instance.folder error:error]
                  : [self->_launcher.keepAlive turnOnForFolder:instance.folder macroPath:instance.macroPath error:error];
    } done:nil];
}

#pragma mark - Copies, profiles and checks

// A copy of the instance with its profiles and settings, to try another version beside it.
- (void)duplicate:(id)sender {
    FMInstance *instance = [self selected];
    __block FMInstance *copy = nil;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        progress(-1, @"Duplicating");
        copy = [self->_launcher duplicateInstance:instance error:error];
        return copy != nil;
    } done:^(BOOL ok) {
        if (!ok) return;
        [self reloadSelecting:copy.folder];
        [self setStatus:[NSString stringWithFormat:@"Made “%@”.", copy.name]];
    }];
}

- (void)runHistory:(id)sender {
    FMInstance *instance = [self selected];
    NSArray<NSDictionary *> *runs = instance.runs;
    BOOL running = [self selectedRuns];
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Run history for “%@”", instance.name];
    [alert addButtonWithTitle:@"Done"];
    if (!runs.count) {
        alert.informativeText = @"Nothing has run yet. Each run is listed here with when it started, how long it ran and how it ended.";
        return (void)[alert beginSheetModalForWindow:self.window completionHandler:nil];
    }
    // The last 7 days, then each run with the newest first.
    NSTimeInterval now = [NSDate date].timeIntervalSince1970, weekAgo = now - 7 * 86400, seconds = 0;
    NSUInteger count = 0, errors = 0;
    NSMutableArray *blocks = [NSMutableArray array];
    for (NSUInteger i = runs.count; i-- > 0;) {
        NSDictionary *run = runs[i];
        BOOL current = running && i == runs.count - 1 && !run[@"end"];
        if ([run[@"start"] doubleValue] >= weekAgo) {
            count++;
            if ([run[@"result"] isEqual:@"error"]) errors++;
            if (run[@"end"]) seconds += [run[@"end"] doubleValue] - [run[@"start"] doubleValue];
            else if (current) seconds += now - [run[@"start"] doubleValue];
        }
        NSArray *lines = FMRunLines(run, current);
        [blocks addObject:[NSString stringWithFormat:@"%@\n%@", lines[0], lines[1]]];
    }
    long minutes = (long)seconds / 60;
    alert.informativeText = [NSString stringWithFormat:@"Last 7 days: %lu run%@, %ldh %ldm running%@.", (unsigned long)count, count == 1 ? @"" : @"s",
                             minutes / 60, minutes % 60,
                             errors ? [NSString stringWithFormat:@", %lu stopped with an error", (unsigned long)errors] : @""];
    alert.accessoryView = FMNotes([blocks componentsJoinedByString:@"\n\n"]);
    [alert beginSheetModalForWindow:self.window completionHandler:nil];
}

- (void)healthCheck:(id)sender {
    FMInstance *instance = [self selected];
    __block NSArray<NSDictionary *> *checks = nil;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        progress(-1, @"Checking");
        checks = [self->_launcher healthCheckFor:instance];
        return YES;
    } done:^(BOOL ok) {
        NSMutableArray *lines = [NSMutableArray array];
        BOOL permission = NO, problems = NO;
        NSArray *names = [FMPermissions() valueForKey:@"name"];
        for (NSDictionary *check in checks) {
            BOOL good = [check[@"ok"] boolValue];
            problems |= !good;
            permission |= !good && [names containsObject:check[@"name"]];
            [lines addObject:[NSString stringWithFormat:@"%@  %@: %@", good ? @"OK" : @"Problem", check[@"name"], check[@"detail"]]];
        }
        NSAlert *alert = FMAlert();
        alert.messageText = problems ? @"Something needs attention" : @"Everything looks good";
        alert.informativeText = [lines componentsJoinedByString:@"\n"];
        [alert addButtonWithTitle:@"Done"];
        [alert addButtonWithTitle:@"Copy Report"];
        if (permission) [alert addButtonWithTitle:@"Open Setup"];
        [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
            if (response == NSAlertSecondButtonReturn) {
                [[NSPasteboard generalPasteboard] clearContents];
                [[NSPasteboard generalPasteboard] setString:[self->_launcher reportFor:instance checks:checks
                                                                               running:[self->_runningFolder isEqualToString:instance.folder]]
                                                    forType:NSPasteboardTypeString];
                [self setStatus:@"Copied a report with your versions and the health check. Paste it into a support message."];
            }
            if (response == NSAlertThirdButtonReturn) [self showSetup:nil];
        }];
    }];
}

- (BOOL)syncingProfiles {
    return _profilesPage.syncsAutomatically;
}

// Brings the instances' profiles together in the background, except the running one's.
- (void)syncProfiles {
    if (![self syncingProfiles]) return;
    NSString *running = _runningFolder;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{ [self->_launcher syncProfilesSkipping:running]; });
}

// The page where profiles are backed up, restored and shared between instances.
- (void)showProfiles:(id)sender {
    if (_profilesPage.hidden) {
        _profilesPage.note = nil;
        [_profilesPage reload];
    }
    _remotePage.hidden = YES;
    _profilesPage.hidden = NO;
    _settingsPage.hidden = YES;
    [self refresh];
}

- (void)showSettings:(id)sender {
    [_settingsPage reload];
    _remotePage.hidden = YES;
    _settingsPage.hidden = NO;
    _profilesPage.hidden = YES;
    [self refresh];
}

// Back to the selected instance from Profiles or Settings.
- (void)showInstances {
    if (_remotePage.hidden && _profilesPage.hidden && _settingsPage.hidden) return;
    _remotePage.hidden = _profilesPage.hidden = _settingsPage.hidden = YES;
    [self refresh];
    [self pollLog];
}

// A click on an instance shows it, even the one already selected.
- (void)rowClicked:(id)sender {
    if (_table.clickedRow >= 0) [self showInstances];
}

- (void)deleteProfile:(NSString *)name from:(FMInstance *)instance {
    if (_task && [_runningFolder isEqualToString:instance.folder]) {
        return [self alert:@"Close the macro first" info:[NSString stringWithFormat:@"“%@” is running, so its profiles are in use.", instance.name]];
    }
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Delete “%@” from “%@”?", name, instance.name];
    alert.informativeText = @"The profile moves to the Trash, and this instance stops sharing it. Other instances keep their copies.";
    [alert addButtonWithTitle:@"Delete"];
    [alert addButtonWithTitle:@"Cancel"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSAlertFirstButtonReturn) return;
        NSError *error = nil;
        if (![self->_launcher deleteProfile:name from:instance error:&error]) return [self alert:@"Couldn't delete the profile" info:error.localizedDescription];
        self->_profilesPage.note = [NSString stringWithFormat:@"Deleted “%@” from “%@”.", name, instance.name];
        [self->_profilesPage reload];
    }];
}

- (void)exportProfiles:(FMInstance *)instance {
    NSSavePanel *panel = [NSSavePanel savePanel];
    panel.nameFieldStringValue = [instance.name stringByAppendingString:@" profiles.zip"];
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSModalResponseOK) return;
        NSURL *url = panel.URL;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            progress(-1, @"Exporting profiles");
            return [self->_launcher exportProfilesFor:instance to:url.path error:error];
        } done:^(BOOL ok) {
            if (!ok) return;
            [[NSWorkspace sharedWorkspace] activateFileViewerSelectingURLs:@[url]];
            [self setStatus:@"Saved the profiles."];
        }];
    }];
}

- (void)importProfiles:(FMInstance *)instance {
    NSOpenPanel *panel = [NSOpenPanel openPanel];
    panel.canChooseFiles = YES;
    panel.canChooseDirectories = NO;
    panel.allowedFileTypes = @[@"zip"];
    panel.message = @"Choose a zip of profiles.";
    panel.prompt = @"Import";
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSModalResponseOK) return;
        NSString *zip = panel.URL.path;
        __block NSString *unpacked = nil;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            progress(-1, @"Reading the profiles");
            unpacked = [self->_launcher unpackProfiles:zip error:error];
            return unpacked != nil;
        } done:^(BOOL ok) {
            if (!ok) return;
            NSArray *names = [self->_launcher profileNamesIn:unpacked];
            NSMutableArray *existing = [NSMutableArray array];
            for (NSString *name in names) {
                if ([self->_launcher instance:instance hasProfileNamed:name]) [existing addObject:name];
            }
            if (!existing.count) return [self finishImport:unpacked into:instance count:names.count];
            NSAlert *alert = FMAlert();
            alert.messageText = existing.count == 1 ? @"Replace 1 profile?"
                                                    : [NSString stringWithFormat:@"Replace %lu profiles?", (unsigned long)existing.count];
            alert.informativeText = [NSString stringWithFormat:@"%@ already exist%@ in “%@”. The old ones move to the Trash.",
                                     [existing componentsJoinedByString:@", "], existing.count == 1 ? @"s" : @"", instance.name];
            [alert addButtonWithTitle:@"Replace"];
            [alert addButtonWithTitle:@"Cancel"];
            [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse answer) {
                if (answer == NSAlertFirstButtonReturn) return [self finishImport:unpacked into:instance count:names.count];
                [[NSFileManager defaultManager] removeItemAtPath:unpacked error:nil];
            }];
        }];
    }];
}

- (void)finishImport:(NSString *)unpacked into:(FMInstance *)instance count:(NSUInteger)count {
    [self work:^BOOL(FMProgress progress, NSError **error) {
        progress(-1, @"Importing profiles");
        BOOL ok = [self->_launcher importProfilesFrom:unpacked into:instance error:error];
        [[NSFileManager defaultManager] removeItemAtPath:unpacked error:nil];
        return ok;
    } done:^(BOOL ok) {
        if (!ok) return;
        [self setStatus:count == 1 ? @"Imported 1 profile." : [NSString stringWithFormat:@"Imported %lu profiles.", (unsigned long)count]];
        [self->_profilesPage reload];
    }];
}

#pragma mark - Launcher update and menu bar

// Looks for a newer launcher. At startup it's quiet; from the menu it says what it found.
- (void)checkLauncher:(BOOL)announce {
    if (_checkingLauncher) return;
    _checkingLauncher = YES;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSError *error = nil;
        FMLauncherUpdate *update = [self->_launcher launcherUpdate:&error];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_checkingLauncher = NO;
            if (update) self->_launcherUpdate = update;
            [self refresh];
            if (!announce) return [self notifyUpdates];
            if (update) return [self updateLauncher:nil];
            if (error) return [self alert:@"Couldn't check for updates" info:error.localizedDescription];
            [self alert:@"The launcher is up to date" info:[@"You have version " stringByAppendingString:self->_launcher.launcherVersion]];
        });
    });
}

- (void)checkUpdates:(id)sender {
    _releases = nil;
    [self checkForUpdates];
    [self checkLauncherUpdates:nil];
}

- (void)checkLauncherUpdates:(id)sender {
    if (_launcherUpdate) [self updateLauncher:nil];
    else [self checkLauncher:YES];
}

// fuzzylauncher://update-launcher, from the Remote dashboard. It installs the newest release without asking,
// and only while no macro runs, since the launcher restarts.
- (void)updateLauncherFromLink {
    if (_task || _busy || _checkingLauncher) return [self setStatus:@"The launcher can update once Macro is closed."];
    _checkingLauncher = YES;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSError *error = nil;
        FMLauncherUpdate *update = [self->_launcher launcherUpdate:&error];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_checkingLauncher = NO;
            if (!update) return [self setStatus:error ? error.localizedDescription : @"The launcher is up to date."];
            if (self->_task || self->_busy) return;
            self->_launcherUpdate = update;
            [self refresh];
            [self work:^BOOL(FMProgress progress, NSError **failure) {
                return [self->_launcher installLauncherUpdate:update progress:progress error:failure];
            } done:^(BOOL ok) {
                if (!ok) return;
                self->_updatingLauncher = YES;
                [NSApp terminate:nil];
            }];
        });
    });
}

// fuzzylauncher://update-macro?folder=, from the Remote dashboard. It installs the instance's newest version without
// asking and leaves the macro closed. The dashboard shows how it went.
- (void)updateMacroFromLink:(NSString *)folder {
    FMInstance *instance = [self instanceInFolder:folder];
    // A second request while one is installing leaves the first one's progress alone.
    if (!instance || [_remoteUpdate[@"state"] isEqual:@"updating"]) return;
    if (!_launcher.platform || _task || _busy || ![self canChangeInstance:instance]) {
        _remoteUpdate = @{@"folder": folder, @"state": @"failed", @"version": @""};
        return [self setStatus:[NSString stringWithFormat:@"“%@” can update once Macro is closed.", instance.name]];
    }
    // A restart that was waiting after a crash would open the macro again.
    _restartToken++;
    _remoteUpdate = @{@"folder": folder, @"state": @"updating", @"version": [self updateFor:instance].tag ?: @""};
    __block NSArray *releases = nil;
    __block NSString *updated = nil, *failed = nil;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        progress(-1, @"Checking for updates");
        NSError *problem = nil;
        releases = [self->_launcher releases:&problem];
        FMRelease *release = FMNewerRelease(releases, instance);
        if (releases && !release) updated = instance.version;
        else if (release && [self->_launcher installRelease:release.tag into:instance progress:progress error:&problem]) updated = release.tag;
        if (!updated) failed = problem.localizedDescription ?: @"Something went wrong.";
        return YES;
    } done:^(BOOL ok) {
        if (releases.count) self->_releases = releases;
        self->_remoteUpdate = @{@"folder": folder, @"state": updated ? @"updated" : @"failed", @"version": updated ?: @""};
        if (updated) [self setStatus:[NSString stringWithFormat:@"“%@” is on %@.", instance.name, updated]];
        else [self notify:[NSString stringWithFormat:@"“%@” couldn't update", instance.name] body:failed];
    }];
}

// Tells the Remote bridge which instances have a newer version and how the last update from the dashboard went.
- (void)shareUpdates {
    if (_task) _remoteUpdate = nil;
    NSString *folder = [_launcher.root stringByAppendingPathComponent:@"instances"];
    if (![[NSFileManager defaultManager] fileExistsAtPath:[folder stringByAppendingPathComponent:@"remote-computer-id"]]) return;
    NSMutableDictionary *updates = [NSMutableDictionary dictionary];
    for (FMInstance *instance in _instances) {
        FMRelease *update = [self updateFor:instance];
        if (update && ![_launcher.keepAlive isOnForFolder:instance.folder]) updates[instance.folder] = update.tag;
    }
    NSDictionary *shared = @{@"updates": updates, @"last": _remoteUpdate ?: @{}};
    if ([shared isEqual:_sharedUpdates]) return;
    NSData *data = [NSJSONSerialization dataWithJSONObject:shared options:0 error:nil];
    if ([data writeToFile:[folder stringByAppendingPathComponent:@"remote-updates.json"] atomically:YES]) _sharedUpdates = shared;
}

- (void)updateLauncher:(id)sender {
    FMLauncherUpdate *update = _launcherUpdate;
    if (!update || _busy) return;
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Update the launcher to %@?", update.version];
    alert.informativeText = [NSString stringWithFormat:@"It's on %@ now. The launcher restarts when the update is in.%@", _launcher.launcherVersion,
                             update.notes.length ? @"\n\nWhat's new:" : @""];
    if (update.notes.length) alert.accessoryView = FMNotes(update.notes);
    [alert addButtonWithTitle:@"Update"];
    [alert addButtonWithTitle:@"Cancel"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSAlertFirstButtonReturn) return;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            return [self->_launcher installLauncherUpdate:update progress:progress error:error];
        } done:^(BOOL ok) {
            if (!ok) return;
            self->_updatingLauncher = YES;
            [NSApp terminate:nil];
        }];
    }];
}

- (BOOL)menuBarOn {
    id on = [_launcher settings][@"menuBar"];
    return on ? [on boolValue] : YES;
}

- (void)toggleMenuBar:(id)sender {
    NSMutableDictionary *settings = [_launcher settings];
    settings[@"menuBar"] = @(![self menuBarOn]);
    [_launcher saveSettings:settings];
    [self updateStatusItem];
    [_settingsPage reload];
}

- (void)showLauncher:(id)sender {
    [self showWindow:nil];
    [self.window deminiaturize:nil];
    [NSApp activateIgnoringOtherApps:YES];
}

- (BOOL)validateMenuItem:(NSMenuItem *)item {
    SEL action = item.action;
    if (action == @selector(toggleMenuBar:)) item.state = [self menuBarOn] ? NSControlStateValueOn : NSControlStateValueOff;
    if (action == @selector(showSettings:)) return _launcher.platform && _setup.hidden;
    if (action == @selector(newInstance:) || action == @selector(addExisting:) || action == @selector(chooseExistance:)) return _launcher.platform && _setup.hidden && !_busy;
    BOOL ready = _launcher.platform && [self selected] && _setup.hidden && !_busy;
    if (action == @selector(restoreBackup:)) return _launcher.platform && _setup.hidden && !_busy;
    if (action == @selector(openFolder:) || action == @selector(healthCheck:) || action == @selector(runHistory:) || action == @selector(schedule:) ||
        action == @selector(copyStartLink:) || action == @selector(backUp:) || action == @selector(keepRunning:)) return ready;
    // The rest change the instance, so they wait for its macro to close.
    if (action == @selector(pairRemote:)) return _instances.count > 0;
    if (action == @selector(delete:) || action == @selector(rename:) || action == @selector(duplicate:)) return ready && ![self selectedRuns];
    if (action == @selector(changeVersion:) || action == @selector(updateFromCommit:) ||
        action == @selector(goBack:) || action == @selector(repair:)) return ready && [self canChangeInstance:[self selected]];
    return YES;
}

#pragma mark - Instance menu

- (FMButton *)iconButton:(NSString *)icon tip:(NSString *)tip action:(SEL)action {
    FMButton *button = [[FMButton alloc] initWithTitle:@"" style:FMButtonQuiet target:self action:action];
    button.icon = icon;
    button.toolTip = tip;
    return button;
}

// What can be done with the selected instance. Under More, and under a right click on it in the sidebar.
- (void)fillInstanceMenu:(NSMenu *)menu {
    [menu removeAllItems];
    FMInstance *instance = [self selected];
    if (!instance) return;
    void (^add)(NSString *, SEL) = ^(NSString *title, SEL action) {
        [menu addItemWithTitle:title action:action keyEquivalent:@""].target = self;
    };
    add(@"Open Folder", @selector(openFolder:));
    add(@"Health Check…", @selector(healthCheck:));
    add(@"Run History…", @selector(runHistory:));
    add(@"Schedule…", @selector(schedule:));
    NSMenuItem *keepRunning = [menu addItemWithTitle:@"Keep Running" action:@selector(keepRunning:) keyEquivalent:@""];
    keepRunning.target = self;
    keepRunning.state = [_launcher.keepAlive isOnForFolder:instance.folder] ? NSControlStateValueOn : NSControlStateValueOff;

    add(@"Copy Start Link", @selector(copyStartLink:));
    [menu addItem:[NSMenuItem separatorItem]];
    add(@"Change Version…", @selector(changeVersion:));
    add(@"Update from a Commit…", @selector(updateFromCommit:));
    NSString *previous = [_launcher previousVersionOf:instance];
    if (previous) add([NSString stringWithFormat:@"Go Back to %@…", previous], @selector(goBack:));
    add(@"Repair…", @selector(repair:));
    add(@"Duplicate", @selector(duplicate:));
    add(@"Back Up…", @selector(backUp:));
    [menu addItem:[NSMenuItem separatorItem]];
    add(@"Rename…", @selector(rename:));
    // An instance for a copy the user already had only forgets it; the files stay.
    add(instance.externalPath ? @"Remove…" : @"Delete…", @selector(delete:));
}

- (void)showMore:(NSButton *)sender {
    NSMenu *menu = [NSMenu new];
    [self fillInstanceMenu:menu];
    [menu popUpMenuPositioningItem:nil atLocation:NSMakePoint(NSWidth(sender.bounds) - menu.size.width, -4) inView:sender];
}

// The sidebar's menu is for the instance that was right-clicked, so that one is selected first. While the
// launcher is busy the selection can't move, and then there is no menu.
- (void)menuNeedsUpdate:(NSMenu *)menu {
    NSInteger row = _table.clickedRow;
    if (row >= 0 && row != _table.selectedRow && [self selectionShouldChangeInTableView:_table]) {
        [_table selectRowIndexes:[NSIndexSet indexSetWithIndex:row] byExtendingSelection:NO];
    }
    if (row < 0 || row != _table.selectedRow) return [menu removeAllItems];
    [self fillInstanceMenu:menu];
}

// What the macro is doing, in the menu bar: a dot that's green when it's running and honey while it changes.
- (void)updateStatusItem {
    if (![self menuBarOn] && NSApp.activationPolicy == NSApplicationActivationPolicyRegular) {
        if (_statusItem) [[NSStatusBar systemStatusBar] removeStatusItem:_statusItem];
        _statusItem = nil;
        return;
    }
    if (!_statusItem) _statusItem = [[NSStatusBar systemStatusBar] statusItemWithLength:NSVariableStatusItemLength];
    NSString *word = _task ? [self runWord] : @"Idle";
    NSColor *dot = !_task ? [NSColor secondaryLabelColor] : [self runSettled] ? FMLive : FMHoney;
    NSMutableAttributedString *title = [[NSMutableAttributedString alloc] initWithString:@"●" attributes:@{NSForegroundColorAttributeName: dot}];
    [title appendAttributedString:[[NSAttributedString alloc] initWithString:[@" " stringByAppendingString:word]]];
    [title addAttribute:NSFontAttributeName value:[NSFont menuBarFontOfSize:0] range:NSMakeRange(0, title.length)];
    _statusItem.button.attributedTitle = title;

    NSMenu *menu = [NSMenu new];
    NSString *line = _task ? [NSString stringWithFormat:@"%@ — %@", [self instanceInFolder:_runningFolder].name ?: @"Fuzzy Macro", word]
                           : @"Nothing running";
    NSMenuItem *info = [menu addItemWithTitle:line action:nil keyEquivalent:@""];
    info.enabled = NO;
    [menu addItem:[NSMenuItem separatorItem]];
    if ([self addLaunchItemsTo:menu]) [menu addItem:[NSMenuItem separatorItem]];
    [menu addItemWithTitle:@"Show Launcher" action:@selector(showLauncher:) keyEquivalent:@""].target = self;
    [menu addItemWithTitle:@"Show Status in Menu Bar" action:@selector(toggleMenuBar:) keyEquivalent:@""].target = self;
    [menu addItemWithTitle:@"Quit Launcher" action:@selector(terminate:) keyEquivalent:@""].target = NSApp;
    _statusItem.menu = menu;
}

#pragma mark - Running without the window

// A notification, when Settings allows them. macOS doesn't show one while the launcher is in front, where the
// window already says it.
- (void)notify:(NSString *)title body:(NSString *)body {
    if (![_launcher boolSetting:@"notifications" fallback:YES]) return;
    if (@available(macOS 10.14, *)) {
        UNUserNotificationCenter *center = [UNUserNotificationCenter currentNotificationCenter];
        [center requestAuthorizationWithOptions:UNAuthorizationOptionAlert | UNAuthorizationOptionSound completionHandler:^(BOOL granted, NSError *error) {
            if (!granted) return;
            UNMutableNotificationContent *content = [UNMutableNotificationContent new];
            content.title = title;
            content.body = body;
            content.sound = [UNNotificationSound defaultSound];
            [center addNotificationRequest:[UNNotificationRequest requestWithIdentifier:[NSUUID UUID].UUIDString content:content trigger:nil]
                     withCompletionHandler:nil];
        }];
    } else {
        NSUserNotification *notification = [NSUserNotification new];
        notification.title = title;
        notification.informativeText = body;
        notification.soundName = NSUserNotificationDefaultSoundName;
        [[NSUserNotificationCenter defaultUserNotificationCenter] deliverNotification:notification];
    }
}

// Tells the user about each new version once.
- (void)notifyUpdates {
    NSMutableDictionary *settings = [_launcher settings];
    NSMutableArray *told = [settings[@"notified"] isKindOfClass:[NSArray class]] ? [settings[@"notified"] mutableCopy] : [NSMutableArray array];
    NSUInteger before = told.count;
    for (FMInstance *instance in _instances) {
        FMRelease *update = [self updateFor:instance];
        if (!update || [told containsObject:update.tag]) continue;
        [told addObject:update.tag];
        [self notify:[NSString stringWithFormat:@"Fuzzy Macro %@ is out", update.tag]
                body:[NSString stringWithFormat:@"Update “%@” from the launcher.", instance.name]];
    }
    NSString *launcher = _launcherUpdate ? [@"launcher " stringByAppendingString:_launcherUpdate.version] : nil;
    if (launcher && ![told containsObject:launcher]) {
        [told addObject:launcher];
        [self notify:[NSString stringWithFormat:@"Fuzzy Macro Launcher %@ is out", _launcherUpdate.version] body:@"Update it from the launcher's sidebar."];
    }
    if (told.count == before) return;
    settings[@"notified"] = told;
    [_launcher saveSettings:settings];
}

- (void)trackUsageFor:(FMInstance *)instance {
    if (![_usageFolder isEqualToString:instance.folder]) [_usageRows removeAllObjects];
    _usageFolder = instance.folder;
    _usageCheckedAt = nil;
}

// Measures the running macro every 2 seconds, keeping the last hour.
- (void)measureUsage {
    if (!_task || !_opened || _closing || _measuring || (_usageCheckedAt && -[_usageCheckedAt timeIntervalSinceNow] < 2)) return;
    NSTask *task = _task;
    pid_t measuredPID = _recoveredPID ?: task.processIdentifier;
    _measuring = YES;
    _usageCheckedAt = [NSDate date];
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSDictionary *usage = [self->_launcher usageOfProcess:measuredPID];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_measuring = NO;
            if (!usage || task != self->_task) return;
            self->_usage = usage;
            NSDateFormatter *formatter = [NSDateFormatter new];
            formatter.dateFormat = @"yyyy-MM-dd HH:mm:ss";
            formatter.locale = [NSLocale localeWithLocaleIdentifier:@"en_US_POSIX"];
            [self->_usageRows addObject:[NSString stringWithFormat:@"%@,%.1f,%.0f\n", [formatter stringFromDate:[NSDate date]],
                                         [usage[@"cpu"] doubleValue], [usage[@"memory"] doubleValue] / 1048576]];
            if (self->_usageRows.count > 1800) [self->_usageRows removeObjectAtIndex:0];
            [self showState];
        });
    });
}

// Starts and closes instances at their scheduled times. Opening the launcher during a scheduled run starts it.
- (void)runSchedules {
    NSString *python = [NSHomeDirectory() stringByAppendingPathComponent:@"fuzzy-macro-env/bin/python"];
    if (!_replacingEnvironment && !_remoteMonitor.running && [[NSFileManager defaultManager] isExecutableFileAtPath:python]) {
        _remoteMonitor = [NSTask new];
        _remoteMonitor.launchPath = python;
        _remoteMonitor.arguments = @[@"-I", [NSBundle.mainBundle.resourcePath stringByAppendingPathComponent:@"remote/fuzzy_remote.py"], [_launcher.root stringByAppendingPathComponent:@"instances"], @"--monitor", [NSString stringWithFormat:@"%d", getpid()]];
        _remoteMonitor.standardOutput = NSFileHandle.fileHandleWithNullDevice;
        _remoteMonitor.standardError = NSFileHandle.fileHandleWithNullDevice;
        @try { [_remoteMonitor launch]; } @catch (NSException *exception) {}
    }

    NSDateComponents *now = [[NSCalendar currentCalendar] components:NSCalendarUnitHour | NSCalendarUnitMinute fromDate:[NSDate date]];
    NSString *minute = [NSString stringWithFormat:@"%02ld:%02ld", (long)now.hour, (long)now.minute];
    if (![minute isEqualToString:_scheduleMinute]) {
        BOOL first = !_scheduleMinute;
        _scheduleMinute = minute;
        if (!_scheduleWaits) _scheduleDue = nil;
        for (FMInstance *instance in _instances) {
            if (!instance.scheduleStart) continue;
            BOOL runs = _task && [_runningFolder isEqualToString:instance.folder];
            if (runs && [instance.scheduleStop isEqualToString:minute]) {
                _stopReason = @"schedule";
                [self stop];
            }
            if ([instance.scheduleStart isEqualToString:minute] || (first && FMInSchedule(minute, instance.scheduleStart, instance.scheduleStop))) {
                _scheduleDue = instance.folder;
            }
        }
    }
    // A busy launcher gets until the end of the minute, or longer when it's updating the environment.
    FMInstance *instance = _scheduleDue ? [self instanceInFolder:_scheduleDue] : nil;
    _scheduleWaits = instance && (_scheduleWaits || _updatingEnvironments);
    if (!instance || _busy) return;
    BOOL waited = _scheduleWaits;
    _scheduleDue = nil;
    _scheduleWaits = NO;
    // The run can be over by now, or the schedule turned off.
    if (waited && (!instance.scheduleStart || !FMInSchedule(minute, instance.scheduleStart, instance.scheduleStop))) {
        [self notify:[NSString stringWithFormat:@"“%@” didn't start on schedule", instance.name] body:@"The launcher was updating the Python environment."];
        return;
    }
    if (_task && [_runningFolder isEqualToString:instance.folder]) return;
    NSString *problem = [self launchFromOutside:instance autostart:YES reason:@"schedule" update:instance.scheduleUpdate];
    if (problem) [self notify:[NSString stringWithFormat:@"“%@” didn't start on schedule", instance.name] body:problem];
}

// Launches an instance for a schedule or a link, without asking anything. Returns why it couldn't, or nil.
- (NSString *)launchFromOutside:(FMInstance *)instance autostart:(BOOL)autostart reason:(NSString *)reason update:(BOOL)update {
    if (!_launcher.platform) return _launcher.unsupportedReason;
    if (_busy) return @"The launcher was busy. Try again when it's done.";
    if (_task) return [NSString stringWithFormat:@"“%@” is running, and only one Fuzzy Macro can run at a time.",
                       [self instanceInFolder:_runningFolder].name ?: @"Fuzzy Macro"];
    if (!_setup.ready) return @"Fuzzy Macro needs permissions first. Open Setup in the launcher.";
    [self showInstances];
    [self reloadSelecting:instance.folder];
    _startReason = reason;
    // An instance installed from a commit stays on it, since that was chosen on purpose.
    if (update && !instance.commit && ![_launcher.keepAlive isOnForFolder:instance.folder]) [self updateThenLaunch:instance autostart:autostart];
    else [self launch:instance autostart:autostart unattended:YES];
    return nil;
}

// A scheduled start with Update before starting: installs the newest version, then launches. When it can't
// update, it launches what's there, since a missed run costs more than an old version.
- (void)updateThenLaunch:(FMInstance *)instance autostart:(BOOL)autostart {
    __block NSArray *releases = nil;
    __block NSString *updated = nil, *failed = nil;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        progress(-1, @"Checking for updates");
        releases = [self->_launcher releases:nil];
        FMRelease *release = FMNewerRelease(releases, instance);
        if (!release) return YES;
        progress(-1, [NSString stringWithFormat:@"Updating to %@", release.tag]);
        NSError *problem = nil;
        if ([self->_launcher installRelease:release.tag into:instance progress:progress error:&problem]) updated = release.tag;
        else failed = problem.localizedDescription ?: @"Something went wrong.";
        return YES;
    } done:^(BOOL ok) {
        if (releases.count) self->_releases = releases;
        if (updated) [self notify:[NSString stringWithFormat:@"“%@” updated to %@", instance.name, updated] body:@"Starting it now."];
        if (failed) [self notify:[NSString stringWithFormat:@"“%@” couldn't update", instance.name]
                            body:[failed stringByAppendingString:@" Starting the version it has."]];
        [self launch:instance autostart:autostart unattended:YES];
    }];
}

- (void)schedule:(id)sender {
    FMInstance *instance = [self selected];
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Schedule “%@”", instance.name];
    alert.informativeText = @"Fuzzy Macro starts at the first time and closes at the second, every day. The launcher has to be open, "
                             "so turn on Open at startup in Settings to keep the schedule after a restart. Update before starting installs the newest "
                             "version first.";
    [alert addButtonWithTitle:@"Save"];
    [alert addButtonWithTitle:@"Cancel"];
    NSView *box = [[NSView alloc] initWithFrame:NSMakeRect(0, 0, 300, 124)];
    NSButton *on = [NSButton checkboxWithTitle:@"Run every day" target:nil action:nil];
    on.frame = NSMakeRect(0, 102, 300, 20);
    on.state = instance.scheduleStart ? NSControlStateValueOn : NSControlStateValueOff;
    [box addSubview:on];
    NSDatePicker *(^picker)(NSString *, NSString *, CGFloat) = ^NSDatePicker *(NSString *label, NSString *time, CGFloat y) {
        NSTextField *name = [NSTextField labelWithString:label];
        name.frame = NSMakeRect(0, y + 3, 70, 18);
        [box addSubview:name];
        NSDatePicker *field = [[NSDatePicker alloc] initWithFrame:NSMakeRect(76, y, 110, 26)];
        field.datePickerStyle = NSDatePickerStyleTextFieldAndStepper;
        field.datePickerElements = NSDatePickerElementFlagHourMinute;
        NSArray *parts = [time componentsSeparatedByString:@":"];
        NSDateComponents *components = [NSDateComponents new];
        components.hour = parts.count == 2 ? [parts[0] integerValue] : 0;
        components.minute = parts.count == 2 ? [parts[1] integerValue] : 0;
        field.dateValue = [[NSCalendar currentCalendar] dateFromComponents:components];
        [box addSubview:field];
        return field;
    };
    NSDatePicker *start = picker(@"Start at", instance.scheduleStart ?: @"23:00", 68);
    NSDatePicker *stop = picker(@"Close at", instance.scheduleStop ?: @"07:00", 34);
    NSButton *update = [NSButton checkboxWithTitle:@"Update before starting" target:nil action:nil];
    update.frame = NSMakeRect(0, 4, 300, 20);
    update.state = instance.scheduleUpdate ? NSControlStateValueOn : NSControlStateValueOff;
    update.toolTip = @"Installs the newest version first. If it can't, it starts the one it has. Go Back returns to the old one.";
    [box addSubview:update];
    alert.accessoryView = box;
    if ([alert runModal] != NSAlertFirstButtonReturn) return;
    NSString *(^time)(NSDatePicker *) = ^NSString *(NSDatePicker *field) {
        NSDateComponents *c = [[NSCalendar currentCalendar] components:NSCalendarUnitHour | NSCalendarUnitMinute fromDate:field.dateValue];
        return [NSString stringWithFormat:@"%02ld:%02ld", (long)c.hour, (long)c.minute];
    };
    BOOL scheduled = on.state == NSControlStateValueOn;
    if (scheduled && [time(start) isEqualToString:time(stop)]) {
        return [self alert:@"Pick two different times" info:@"The schedule needs a time to start and a different time to close."];
    }
    instance.scheduleStart = scheduled ? time(start) : nil;
    instance.scheduleStop = scheduled ? time(stop) : nil;
    instance.scheduleUpdate = scheduled && update.state == NSControlStateValueOn;
    [instance save];
    [self reloadSelecting:instance.folder];
}

// A link that starts the instance, for Shortcuts, Terminal or a Stream Deck.
- (void)copyStartLink:(id)sender {
    FMInstance *instance = [self selected];
    NSString *name = [instance.name stringByAddingPercentEncodingWithAllowedCharacters:[NSCharacterSet URLQueryAllowedCharacterSet].mutableCopy];
    name = [name stringByReplacingOccurrencesOfString:@"&" withString:@"%26"];
    [[NSPasteboard generalPasteboard] clearContents];
    [[NSPasteboard generalPasteboard] setString:[@"fuzzylauncher://start?instance=" stringByAppendingString:name] forType:NSPasteboardTypeString];
    [self setStatus:[NSString stringWithFormat:@"Copied a link that starts “%@”. Open it from Shortcuts, Terminal or a Stream Deck.", instance.name]];
}

// fuzzylauncher://launch opens an instance's macro, start also starts it, and close closes whatever runs.
// ?instance= names the instance; without it, the selected one.
- (void)openLink:(NSURL *)url {
    NSString *action = url.host.lowercaseString;
    if ([action isEqualToString:@"close"]) {
        for (NSURLQueryItem *item in [NSURLComponents componentsWithURL:url resolvingAgainstBaseURL:NO].queryItems) {
            if ([item.name isEqualToString:@"folder"] && ![item.value isEqualToString:_runningFolder]) return;
        }
        if (_task) [self stop];
        return;
    }
    if ([action isEqualToString:@"update-launcher"]) return [self updateLauncherFromLink];
    if ([action isEqualToString:@"update-macro"]) {
        for (NSURLQueryItem *item in [NSURLComponents componentsWithURL:url resolvingAgainstBaseURL:NO].queryItems) {
            if ([item.name isEqualToString:@"folder"] && item.value) return [self updateMacroFromLink:item.value];
        }
        return;
    }
    if (![action isEqualToString:@"launch"] && ![action isEqualToString:@"start"]) return;
    NSString *name = nil;
    for (NSURLQueryItem *item in [NSURLComponents componentsWithURL:url resolvingAgainstBaseURL:NO].queryItems) {
        if ([item.name isEqualToString:@"instance"]) name = item.value;
    }
    FMInstance *instance = name ? nil : [self selected];
    for (FMInstance *candidate in _instances) {
        if (name && [candidate.name caseInsensitiveCompare:name] == NSOrderedSame) instance = candidate;
    }
    if (!instance) {
        NSString *problem = name ? [NSString stringWithFormat:@"There's no instance named “%@”.", name] : @"There are no instances yet.";
        [self notify:@"Fuzzy Macro didn't launch" body:problem];
        return [self setStatus:problem];
    }
    if (_task && [_runningFolder isEqualToString:instance.folder]) return;
    NSString *problem = [self launchFromOutside:instance autostart:[action isEqualToString:@"start"] reason:@"link" update:NO];
    if (!problem) return;
    [self notify:[NSString stringWithFormat:@"“%@” didn't launch", instance.name] body:problem];
    [self setStatus:problem];
}

// Launch and Close for each instance, in the menu bar's menu and the Dock's. Returns whether it added any.
- (BOOL)addLaunchItemsTo:(NSMenu *)menu {
    for (FMInstance *instance in _instances) {
        BOOL runs = _task && [_runningFolder isEqualToString:instance.folder];
        NSMenuItem *item = [menu addItemWithTitle:[NSString stringWithFormat:runs ? @"Close “%@”" : @"Launch “%@”", instance.name]
                                           action:@selector(menuLaunch:) keyEquivalent:@""];
        item.target = self;
        item.representedObject = instance.folder;
    }
    return _instances.count > 0;
}

- (NSMenu *)dockMenu {
    NSMenu *menu = [NSMenu new];
    [self addLaunchItemsTo:menu];
    return menu;
}

// Works like the Launch button. Anything it needs to ask shows the launcher.
- (void)menuLaunch:(NSMenuItem *)item {
    FMInstance *instance = [self instanceInFolder:item.representedObject];
    if (!instance) return;
    if (_task && [_runningFolder isEqualToString:instance.folder]) return [self stop];
    if (_busy) return [self showLauncher:nil];
    [self showInstances];
    [self reloadSelecting:instance.folder];
    if (_task || !_setup.ready) [self showLauncher:nil];
    [self play:nil];
}

#pragma mark - Going back and backups

- (void)goBack:(id)sender {
    FMInstance *instance = [self selected];
    NSString *previous = [_launcher previousVersionOf:instance];
    if (!previous) return;
    NSAlert *alert = FMAlert();
    alert.messageText = [NSString stringWithFormat:@"Go back to %@?", previous];
    alert.informativeText = [NSString stringWithFormat:@"“%@” is on %@ now. Your profiles and patterns are kept, and you can come back the same way.",
                             instance.name, instance.version];
    [alert addButtonWithTitle:@"Go Back"];
    [alert addButtonWithTitle:@"Cancel"];
    [alert beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSAlertFirstButtonReturn) return;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            return [self->_launcher goBack:instance progress:progress error:error];
        } done:^(BOOL ok) {
            if (ok) [self setStatus:[NSString stringWithFormat:@"Went back to %@.", previous]];
        }];
    }];
}

- (void)backUp:(id)sender {
    FMInstance *instance = [self selected];
    NSDateFormatter *formatter = [NSDateFormatter new];
    formatter.dateFormat = @"yyyy-MM-dd";
    NSSavePanel *panel = [NSSavePanel savePanel];
    panel.nameFieldStringValue = [NSString stringWithFormat:@"%@ backup %@.zip", instance.name, [formatter stringFromDate:[NSDate date]]];
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSModalResponseOK) return;
        NSURL *url = panel.URL;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            progress(-1, @"Backing up");
            return [self->_launcher backUp:instance to:url.path error:error];
        } done:^(BOOL ok) {
            if (!ok) return;
            [[NSWorkspace sharedWorkspace] activateFileViewerSelectingURLs:@[url]];
            [self setStatus:@"Saved the backup."];
        }];
    }];
}

- (void)restoreBackup:(id)sender {
    NSOpenPanel *panel = [NSOpenPanel openPanel];
    panel.canChooseFiles = YES;
    panel.canChooseDirectories = NO;
    panel.allowedFileTypes = @[@"zip"];
    panel.message = @"Choose a backup of Fuzzy Macro. It becomes a new instance.";
    panel.prompt = @"Restore";
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSModalResponseOK) return;
        NSString *zip = panel.URL.path;
        __block FMInstance *instance = nil;
        [self showInstances];
        [self work:^BOOL(FMProgress progress, NSError **error) {
            progress(-1, @"Restoring the backup");
            instance = [self->_launcher restoreBackup:zip error:error];
            return instance != nil;
        } done:^(BOOL ok) {
            if (!ok) return;
            [self reloadSelecting:instance.folder];
            [self setStatus:[NSString stringWithFormat:@"Made “%@” from the backup.", instance.name]];
        }];
    }];
}

#pragma mark - Log and window

- (void)tick:(NSTimer *)timer {
    if (_recoveredPID && FMStartTime(_recoveredPID) != _birth) [self macroEnded:_task];
    if (!_lastJobCheck || -[_lastJobCheck timeIntervalSinceNow] >= 2) [self checkRunningJobs];
    [self pollLog];
    [self probeWindow];
    [self readMacroState];
    [self measureUsage];
    [self runSchedules];
    [self updateEnvironments];
    [self shareUpdates];
    if (-[_updatesCheckedAt timeIntervalSinceNow] > 6 * 3600) {
        _updatesCheckedAt = [NSDate date];
        [self checkForUpdates];
        [self checkLauncher:NO];
        _environmentsPending = _launcher.environmentsPending;
    }
    if (!_setup.hidden) [_setup refreshPermissions];
}

// Follows the run state the macro writes to its file.
- (void)readMacroState {
    if (!_task || !_opened || _closing) return;
    NSString *text = [NSString stringWithContentsOfFile:_stateFile encoding:NSUTF8StringEncoding error:nil];
    NSInteger state = -1;
    if (![[NSScanner scannerWithString:text ?: @""] scanInteger:&state]) state = -1;
    if (state == _macroState) return;
    _macroState = state;
    [self reloadSelecting:[self selected].folder];
}

// The macro has its window open once a browser connects to it. Until then it's still launching.
- (void)probeWindow {
    if (!_task || _opened || _closing || _probing) return;
    NSTask *task = _task;
    _probing = YES;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        BOOL open = [self->_launcher macroWindowOpen:task.processIdentifier];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_probing = NO;
            if (!open || task != self->_task || self->_closing) return;
            self->_opened = YES;
            [self reloadSelecting:[self selected].folder];
        });
    });
}

// The log's text from offset on, without a character cut off at either end. Moves the offset past what it returns.
- (NSString *)readLogFrom:(unsigned long long)offset path:(NSString *)path {
    NSFileHandle *file = [NSFileHandle fileHandleForReadingAtPath:path];
    [file seekToFileOffset:offset];
    NSData *data = [file readDataToEndOfFile];
    [file closeFile];
    const uint8_t *bytes = data.bytes;
    NSUInteger start = 0, end = data.length;
    // A read that starts mid-file may start inside a character, and one that ends may end inside one.
    while (start < end && start < 3 && (bytes[start] & 0xC0) == 0x80) start++;
    for (NSUInteger i = end; i > start && i + 4 > end; i--) {
        uint8_t byte = bytes[i - 1];
        if ((byte & 0xC0) == 0x80) continue;
        NSUInteger length = byte >= 0xF0 ? 4 : byte >= 0xE0 ? 3 : byte >= 0xC0 ? 2 : 1;
        if (end - (i - 1) < length) end = i - 1;
        break;
    }
    _logOffset = offset + end;
    return [[NSString alloc] initWithBytes:bytes + start length:end - start encoding:NSUTF8StringEncoding] ?: @"";
}

// Shows what the macro has written to the selected instance's log: all of the end of it when the log is
// new or was started over, and then only what's added.
- (void)pollLog {
    FMInstance *instance = [self selected];
    if (!instance || !_launcher.platform) return;
    NSString *path = instance.logPath;
    unsigned long long size = [[[NSFileManager defaultManager] attributesOfItemAtPath:path error:nil] fileSize];
    BOOL fresh = ![instance.folder isEqualToString:_logFolder] || size < _logOffset;
    if (!fresh && size == _logOffset) return;

    NSScrollView *scroll = _logView.enclosingScrollView;
    [self fitLog];
    BOOL atEnd = fresh || NSMaxY(scroll.documentVisibleRect) >= NSMaxY(_logView.bounds) - 20;
    NSString *text = @"";
    if (size) {
        // Only the last 200 KB of a long log; the log is for what just happened.
        text = [self readLogFrom:fresh ? (size > 200000 ? size - 200000 : 0) : _logOffset path:path];
    } else {
        _logOffset = 0;
    }
    _logFolder = instance.folder;
    BOOL wasEmpty = !_logRaw.length;
    if (fresh) [_logRaw setString:text];
    else [_logRaw appendString:text];
    // Keep the view light: drop the oldest quarter once the log grows past 400K characters.
    BOOL trimmed = _logRaw.length > 400000;
    if (trimmed) [_logRaw deleteCharactersInRange:NSMakeRange(0, 100000)];
    if (fresh || trimmed || wasEmpty || [self logFiltered]) return [self showLog:atEnd];
    [_logView.textStorage appendAttributedString:[self logText:text color:FMText]];
    if (atEnd) {
        [self fitLog];
        [_logView scrollRangeToVisible:NSMakeRange(_logView.textStorage.length, 0)];
    }
}

- (NSAttributedString *)logText:(NSString *)text color:(NSColor *)color {
    return [[NSAttributedString alloc] initWithString:text attributes:@{
        NSFontAttributeName: [NSFont userFixedPitchFontOfSize:11.5], NSForegroundColorAttributeName: color}];
}

- (BOOL)logFiltered {
    return _errorsOnly.state == NSControlStateValueOn || _logSearch.stringValue.length > 0;
}

// The log's lines that match the search and, with Errors only, that are errors. A traceback counts whole:
// its indented lines and the line after them that names the exception.
- (NSString *)filteredLog {
    if (![self logFiltered]) return _logRaw;
    NSString *query = _logSearch.stringValue;
    BOOL errorsOnly = _errorsOnly.state == NSControlStateValueOn;
    NSArray *keywords = @[@"error", @"exception", @"traceback", @"failed", @"critical", @"fatal"];
    NSMutableString *kept = [NSMutableString string];
    __block BOOL inTraceback = NO;
    [_logRaw enumerateLinesUsingBlock:^(NSString *line, BOOL *stop) {
        BOOL keep = YES;
        if (errorsOnly) {
            if (inTraceback) {
                inTraceback = [line hasPrefix:@" "] || [line hasPrefix:@"\t"];
            } else {
                keep = NO;
                for (NSString *keyword in keywords) {
                    if ([line rangeOfString:keyword options:NSCaseInsensitiveSearch].length) { keep = YES; break; }
                }
                inTraceback = keep && [line rangeOfString:@"Traceback" options:NSCaseInsensitiveSearch].length;
            }
        }
        if (keep && query.length && ![line rangeOfString:query options:NSCaseInsensitiveSearch].length) keep = NO;
        if (keep) [kept appendFormat:@"%@\n", line];
    }];
    return kept;
}

// Draws the log with the search and Errors only applied. Stays where it is unless it was at the end.
- (void)showLog:(BOOL)atEnd {
    NSScrollView *scroll = _logView.enclosingScrollView;
    NSPoint origin = scroll.documentVisibleRect.origin;
    NSString *text = [self filteredLog];
    NSColor *color = FMText;
    if (!text.length) {
        text = _logRaw.length ? @"No matching lines." : @"Nothing logged yet.";
        color = FMDim;
    }
    [_logView.textStorage setAttributedString:[self logText:text color:color]];
    [self fitLog];
    if (atEnd) [_logView scrollRangeToVisible:NSMakeRange(_logView.textStorage.length, 0)];
    else [_logView scrollPoint:origin];
}

- (void)logFilterChanged:(id)sender {
    [self showLog:YES];
}

// The text view only grows to its text some time after the text changes, which would leave a scroll
// to the end short of it. Doing it now keeps the end where it is.
- (void)fitLog {
    [_logView.layoutManager ensureLayoutForTextContainer:_logView.textContainer];
    [_logView sizeToFit];
}

#pragma mark - Instance list

- (NSInteger)numberOfRowsInTableView:(NSTableView *)tableView {
    return _instances.count;
}

- (NSTableRowView *)tableView:(NSTableView *)tableView rowViewForRow:(NSInteger)row {
    FMRowView *view = [FMRowView new];
    view.muted = !_remotePage.hidden || !_profilesPage.hidden || !_settingsPage.hidden;
    return view;
}

- (NSView *)tableView:(NSTableView *)tableView viewForTableColumn:(NSTableColumn *)column row:(NSInteger)row {
    NSTableCellView *cell = [tableView makeViewWithIdentifier:@"cell" owner:self];
    if (!cell) {
        cell = [NSTableCellView new];
        cell.identifier = @"cell";
        NSTextField *name = FMLabel(@"", 14, @"Medium", FMText);
        NSTextField *version = FMLabel(@"", 12, @"Regular", FMDim);
        version.tag = 1;
        [cell addSubview:name];
        [cell addSubview:version];
        cell.textField = name;
        [NSLayoutConstraint activateConstraints:@[
            [name.leadingAnchor constraintEqualToAnchor:cell.leadingAnchor constant:24],
            [name.trailingAnchor constraintLessThanOrEqualToAnchor:cell.trailingAnchor constant:-20],
            [name.bottomAnchor constraintEqualToAnchor:cell.centerYAnchor constant:3],
            [version.leadingAnchor constraintEqualToAnchor:name.leadingAnchor],
            [version.trailingAnchor constraintLessThanOrEqualToAnchor:cell.trailingAnchor constant:-20],
            [version.topAnchor constraintEqualToAnchor:cell.centerYAnchor constant:3],
        ]];
    }
    FMInstance *instance = _instances[row];
    cell.textField.stringValue = instance.name;
    NSString *version = instance.version ?: @"Files missing";
    if (_task && [_runningFolder isEqualToString:instance.folder]) version = [version stringByAppendingFormat:@" · %@", [self runWord]];
    [[cell viewWithTag:1] setStringValue:version];
    return cell;
}

- (void)tableViewSelectionDidChange:(NSNotification *)notification {
    FMInstance *instance = [self selected];
    if (instance) {
        NSMutableDictionary *settings = [_launcher settings];
        settings[@"selected"] = instance.folder;
        [_launcher saveSettings:settings];
    }
    if (_remotePage && !_remotePage.hidden && instance) [self showRemote:nil];
    [self refresh];
    [self pollLog];
}

- (BOOL)selectionShouldChangeInTableView:(NSTableView *)tableView {
    return !_busy && _setup.hidden;
}

@end
