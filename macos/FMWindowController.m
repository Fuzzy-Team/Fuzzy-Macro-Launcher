#import "FMWindowController.h"
#import <QuartzCore/QuartzCore.h>
#import "FMLauncher.h"
#import "FMStyle.h"
#import "FMPermissions.h"
#import "FMSetupView.h"
#include <fcntl.h>
#include <signal.h>


// Alerts are dark too, on every macOS version.
static NSAlert *FMAlert(void) {
    NSAlert *alert = [NSAlert new];
    alert.window.appearance = [NSAppearance appearanceNamed:NSAppearanceNameVibrantDark];
    return alert;
}

// An instance in the sidebar: the selected one gets a soft honey tint and honey text.
@interface FMRowView : NSTableRowView
@end

@implementation FMRowView
- (void)drawSelectionInRect:(NSRect)dirtyRect {
    [FMColor(0xAB8062, 0.15) setFill];
    [[NSBezierPath bezierPathWithRoundedRect:NSInsetRect(self.bounds, 12, 2) xRadius:8 yRadius:8] fill];
}
- (NSBackgroundStyle)interiorBackgroundStyle { return NSBackgroundStyleLight; }
- (void)recolor {
    NSTableCellView *cell = self.numberOfColumns ? [self viewAtColumn:0] : nil;
    cell.textField.textColor = self.selected ? FMHoney : FMText;
}
- (void)setSelected:(BOOL)selected { [super setSelected:selected]; [self recolor]; }
- (void)didAddSubview:(NSView *)view { [super didAddSubview:view]; [self recolor]; }
@end

@interface FMWindowController () <NSTableViewDataSource, NSTableViewDelegate>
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
    FMButton *_newButton, *_addButton, *_folderButton, *_renameButton, *_removeButton;
    // Offered when a newer version than the instance's is out.
    FMButton *_updateButton;
    BOOL _checking;
    // Copy, save and export the log, which the macro writes even when it can't start.
    FMButton *_copyButton;
    NSArray<FMButton *> *_logButtons;
    // The buttons that change the instance, off while its macro runs.
    NSArray<FMButton *> *_actions;
    // Everything that belongs to the selected instance, hidden when there is none.
    NSArray<NSView *> *_instanceViews;
    NSView *_stateDot;
    NSView *_stateBox;
    NSLayoutConstraint *_stateLeading;
    FMProgressBar *_progress;
    NSTextView *_logView;
    NSString *_logFolder;
    unsigned long long _logOffset;
    BOOL _logEmpty;
    BOOL _busy;
    NSString *_busyMessage;
    // A note under the state, like "Stopped with an error", until the next launch.
    NSString *_notice;
    // The macro: started, then its window opened, then closing. Only one runs at a time.
    NSTask *_task;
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
    NSString *_pickerCurrent;
}

- (instancetype)init {
    NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, 900, 600)
                                                   styleMask:NSWindowStyleMaskTitled | NSWindowStyleMaskClosable |
                                                             NSWindowStyleMaskMiniaturizable | NSWindowStyleMaskResizable |
                                                             NSWindowStyleMaskFullSizeContentView
                                                     backing:NSBackingStoreBuffered defer:NO];
    if ((self = [super initWithWindow:window])) {
        _launcher = [FMLauncher new];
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
        // Follows the log as the macro writes it, and notices when the macro's window opens.
        [NSTimer scheduledTimerWithTimeInterval:0.5 target:self selector:@selector(tick:) userInfo:nil repeats:YES];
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

    _newButton = [[FMButton alloc] initWithTitle:@"+  New Instance" style:FMButtonQuiet target:self action:@selector(newInstance:)];
    _addButton = [[FMButton alloc] initWithTitle:@"Add Existing…" style:FMButtonQuiet target:self action:@selector(addExisting:)];

    _title = FMLabel(@"", 30, @"SemiBold", FMText);
    _subtitle = FMLabel(@"", 14, @"Regular", FMDim);
    _subtitle.lineBreakMode = NSLineBreakByWordWrapping;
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

    FMButton *change = [[FMButton alloc] initWithTitle:@"Change Version…" style:FMButtonQuiet target:self action:@selector(changeVersion:)];
    FMButton *repair = [[FMButton alloc] initWithTitle:@"Repair…" style:FMButtonQuiet target:self action:@selector(repair:)];
    FMButton *folder = [[FMButton alloc] initWithTitle:@"Open Folder" style:FMButtonQuiet target:self action:@selector(openFolder:)];
    _renameButton = [[FMButton alloc] initWithTitle:@"Rename…" style:FMButtonQuiet target:self action:@selector(rename:)];
    _removeButton = [[FMButton alloc] initWithTitle:@"Delete…" style:FMButtonDangerous target:self action:@selector(delete:)];
    _renameButton.compact = _removeButton.compact = YES;
    _actions = @[change, repair, _renameButton, _removeButton];
    _folderButton = folder;
    NSStackView *tools = [NSStackView stackViewWithViews:@[change, repair, folder]];
    tools.spacing = 10;
    tools.distribution = NSStackViewDistributionFillEqually;
    tools.translatesAutoresizingMaskIntoConstraints = NO;

    _updateButton = [[FMButton alloc] initWithTitle:@"Update" style:FMButtonPrimary target:self action:@selector(update:)];
    _updateButton.compact = YES;
    _updateButton.hidden = YES;

    NSTextField *logHeader = FMLabel(@"Log", 12, @"Medium", FMDim);
    _copyButton = [[FMButton alloc] initWithTitle:@"Copy" style:FMButtonQuiet target:self action:@selector(copyLog:)];
    FMButton *saveLog = [[FMButton alloc] initWithTitle:@"Save…" style:FMButtonQuiet target:self action:@selector(saveLog:)];
    FMButton *exportDebug = [[FMButton alloc] initWithTitle:@"Export Debug…" style:FMButtonQuiet target:self action:@selector(exportDebug:)];
    FMButton *clearLog = [[FMButton alloc] initWithTitle:@"Clear" style:FMButtonDangerous target:self action:@selector(clearLog:)];
    _logButtons = @[_copyButton, saveLog, exportDebug, clearLog];
    for (FMButton *button in _logButtons) button.compact = YES;
    NSStackView *logTools = [NSStackView stackViewWithViews:_logButtons];
    logTools.spacing = 8;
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

    _instanceViews = @[_play, _renameButton, _removeButton, tools, logHeader, logTools, logPanel];

    for (NSView *view in @[sidebar, divider, header, scroll, _newButton, _addButton, _title, _subtitle, _renameButton, _removeButton,
                           _play, _updateButton, stateBox, tools, logHeader, logTools, logPanel]) {
        [content addSubview:view];
    }
    _setup = [FMSetupView new];
    _setup.hidden = YES;
    __weak FMWindowController *weakSelf = self;
    _setup.done = ^{ [weakSelf finishSetup]; };
    [content addSubview:_setup];
    _stateLeading = [stateBox.leadingAnchor constraintEqualToAnchor:_play.trailingAnchor constant:20];
    NSLayoutXAxisAnchor *left = divider.trailingAnchor;
    [NSLayoutConstraint activateConstraints:@[
        [_setup.topAnchor constraintEqualToAnchor:content.topAnchor],
        [_setup.bottomAnchor constraintEqualToAnchor:content.bottomAnchor],
        [_setup.leadingAnchor constraintEqualToAnchor:divider.trailingAnchor],
        [_setup.trailingAnchor constraintEqualToAnchor:content.trailingAnchor],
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
        [scroll.topAnchor constraintEqualToAnchor:header.bottomAnchor constant:10],
        [scroll.leadingAnchor constraintEqualToAnchor:sidebar.leadingAnchor],
        [scroll.trailingAnchor constraintEqualToAnchor:sidebar.trailingAnchor],
        [scroll.bottomAnchor constraintEqualToAnchor:_newButton.topAnchor constant:-14],
        [_newButton.leadingAnchor constraintEqualToAnchor:sidebar.leadingAnchor constant:16],
        [_newButton.trailingAnchor constraintEqualToAnchor:sidebar.trailingAnchor constant:-16],
        [_newButton.bottomAnchor constraintEqualToAnchor:_addButton.topAnchor constant:-8],
        [_addButton.leadingAnchor constraintEqualToAnchor:_newButton.leadingAnchor],
        [_addButton.trailingAnchor constraintEqualToAnchor:_newButton.trailingAnchor],
        [_addButton.bottomAnchor constraintEqualToAnchor:content.bottomAnchor constant:-18],

        // Who it is: the name and version, with the instance's rename and delete beside them.
        [_title.topAnchor constraintEqualToAnchor:content.topAnchor constant:62],
        [_title.leadingAnchor constraintEqualToAnchor:left constant:44],
        [_title.trailingAnchor constraintLessThanOrEqualToAnchor:_renameButton.leadingAnchor constant:-16],
        [_removeButton.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [_removeButton.centerYAnchor constraintEqualToAnchor:_title.centerYAnchor],
        [_renameButton.trailingAnchor constraintEqualToAnchor:_removeButton.leadingAnchor constant:-8],
        [_renameButton.centerYAnchor constraintEqualToAnchor:_title.centerYAnchor],
        [_subtitle.topAnchor constraintEqualToAnchor:_title.bottomAnchor constant:2],
        [_subtitle.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [_subtitle.trailingAnchor constraintLessThanOrEqualToAnchor:content.trailingAnchor constant:-44],
        [_updateButton.leadingAnchor constraintEqualToAnchor:_subtitle.trailingAnchor constant:14],
        [_updateButton.centerYAnchor constraintEqualToAnchor:_subtitle.centerYAnchor],

        // What it's doing: the launch button and the state of the macro.
        [_play.topAnchor constraintEqualToAnchor:_subtitle.bottomAnchor constant:28],
        [_play.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [_play.widthAnchor constraintEqualToConstant:220],
        _stateLeading,
        [stateBox.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [stateBox.centerYAnchor constraintEqualToAnchor:_play.centerYAnchor],
        [_stateDot.widthAnchor constraintEqualToConstant:8],
        [_stateDot.heightAnchor constraintEqualToConstant:8],
        [_progress.widthAnchor constraintEqualToAnchor:stateBox.widthAnchor],

        // What to do with it, then its log filling the rest.
        [tools.topAnchor constraintEqualToAnchor:_play.bottomAnchor constant:22],
        [tools.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [tools.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [logHeader.topAnchor constraintEqualToAnchor:tools.bottomAnchor constant:22],
        [logHeader.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [logTools.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [logTools.centerYAnchor constraintEqualToAnchor:logHeader.centerYAnchor],
        [logPanel.topAnchor constraintEqualToAnchor:logHeader.bottomAnchor constant:12],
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
    [_table reloadData];
    NSUInteger row = [_instances indexOfObjectPassingTest:^BOOL(FMInstance *i, NSUInteger idx, BOOL *stop) {
        return [i.folder isEqualToString:folder];
    }];
    if (row == NSNotFound && _instances.count) row = 0;
    if (row != NSNotFound) [_table selectRowIndexes:[NSIndexSet indexSetWithIndex:row] byExtendingSelection:NO];
    [self refresh];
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
        _subtitle.stringValue = @"Click New Instance to install Fuzzy Macro, or Add Existing to use a copy you already have.";
    } else {
        _title.stringValue = instance.name;
        NSString *version = instance.version;
        _subtitle.stringValue = version ? [@"Version " stringByAppendingString:version] : @"Files missing";
    }
    // Setup covers the instance, and the sidebar's buttons stay off until it's done.
    BOOL ready = supported && instance && _setup.hidden;
    for (NSView *view in _instanceViews) view.hidden = !ready;
    _play.title = running ? @"Close" : @"Launch";
    _play.running = running;
    // Launching another instance while one runs asks to close it, so only a closing macro blocks it.
    _play.enabled = ready && !_busy && !_closing;
    for (FMButton *button in _actions) button.enabled = ready && !_busy && !running;
    _folderButton.enabled = ready && !_busy;
    for (FMButton *button in _logButtons) button.enabled = ready && !_busy;
    FMRelease *update = ready ? [self updateFor:instance] : nil;
    _updateButton.hidden = !update;
    if (update) _updateButton.title = [@"Update to " stringByAppendingString:update.tag];
    _updateButton.enabled = ready && !_busy && !running;
    _newButton.enabled = _addButton.enabled = supported && !_busy && _setup.hidden;
    // An instance for a copy the user already had only forgets it; the files stay.
    _removeButton.title = instance.externalPath ? @"Remove…" : @"Delete…";
    [self showState];
}

// The newest release that's newer than the instance's version. Betas only count for someone on one, or
// who has turned them on.
- (FMRelease *)updateFor:(FMInstance *)instance {
    NSString *version = instance.version;
    if (!version) return nil;
    // A letter after the numbers marks a beta, like 1.4.1b.
    BOOL beta = [[_launcher settings][@"showBeta"] boolValue] || [[NSCharacterSet letterCharacterSet] characterIsMember:[version characterAtIndex:version.length - 1]];
    for (FMRelease *release in _releases) {
        if (release.beta && !beta) continue;
        return FMCompareVersions(release.tag, version) == NSOrderedDescending ? release : nil;
    }
    return nil;
}

// Looks for new versions quietly, once the window is up. Offline just means no update shows.
- (void)checkForUpdates {
    if (_releases || _checking) return;
    _checking = YES;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSArray *releases = [self->_launcher releases:nil];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_checking = NO;
            if (releases.count) self->_releases = releases;
            [self refresh];
        });
    });
}

// The state beside the Launch button: the run state of the macro, or the launcher's own work.
- (void)showState {
    FMInstance *instance = [self selected];
    BOOL ready = _launcher.platform && instance && _setup.hidden;
    BOOL running = [self selectedRuns];
    _stateBox.hidden = !(ready || _busy);
    // Without an instance there is no button, so the state takes its place.
    _stateLeading.constant = ready ? 20 : -220;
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
    } else {
        _state.stringValue = @"Not running";
        _stateDot.layer.backgroundColor = FMIdle.CGColor;
        FMInstance *other = _task ? [self instanceInFolder:_runningFolder] : nil;
        NSString *otherState = [[self runWord] lowercaseString];
        if ([otherState isEqualToString:@"opened"]) otherState = @"open";
        if (!detail.length && other) detail = [NSString stringWithFormat:@"“%@” is %@.", other.name, otherState];
    }
    _detail.stringValue = detail ?: @"";
    _detail.hidden = !detail.length;
}

- (void)setStatus:(NSString *)message {
    _notice = message;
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

- (void)fillVersions:(BOOL)beta {
    [_versionPopup removeAllItems];
    NSMenuItem *choice = nil;
    for (FMRelease *release in _releases) {
        if (release.beta && !beta && ![release.tag isEqualToString:_pickerCurrent]) continue;
        NSString *title = release.beta ? [release.tag stringByAppendingString:@" (beta)"] : release.tag;
        [_versionPopup addItemWithTitle:title];
        NSMenuItem *item = _versionPopup.lastItem;
        item.representedObject = release.tag;
        if ([release.tag isEqualToString:_pickerCurrent] || (!_pickerCurrent && !choice && !release.beta)) choice = item;
    }
    if (choice) [_versionPopup selectItem:choice];
}

- (void)betaToggled:(NSButton *)checkbox {
    NSMutableDictionary *settings = [_launcher settings];
    settings[@"showBeta"] = @(checkbox.state == NSControlStateValueOn);
    [_launcher saveSettings:settings];
    [self fillVersions:checkbox.state == NSControlStateValueOn];
}

// Shows the version picker. Returns the chosen tag, or nil when cancelled. With name set, it also
// asks for a name and returns it there.
- (NSString *)pickVersion:(NSString *)message button:(NSString *)button current:(NSString *)current name:(NSString **)name {
    NSAlert *alert = FMAlert();
    alert.messageText = message;
    [alert addButtonWithTitle:button];
    [alert addButtonWithTitle:@"Cancel"];

    NSView *box = [[NSView alloc] initWithFrame:NSMakeRect(0, 0, 300, name ? 108 : 56)];
    NSTextField *nameField = nil;
    CGFloat y = box.frame.size.height;
    if (name) {
        nameField = [[NSTextField alloc] initWithFrame:NSMakeRect(0, y - 24, 300, 24)];
        nameField.placeholderString = @"Name";
        nameField.stringValue = *name;
        [box addSubview:nameField];
        y -= 52;
    }
    _pickerCurrent = current;
    _versionPopup = [[NSPopUpButton alloc] initWithFrame:NSMakeRect(-2, y - 26, 304, 26) pullsDown:NO];
    [box addSubview:_versionPopup];
    BOOL beta = [[_launcher settings][@"showBeta"] boolValue];
    NSButton *checkbox = [NSButton checkboxWithTitle:@"Show beta versions" target:self action:@selector(betaToggled:)];
    checkbox.state = beta ? NSControlStateValueOn : NSControlStateValueOff;
    checkbox.frame = NSMakeRect(0, 0, 300, 18);
    [box addSubview:checkbox];
    [self fillVersions:beta];
    alert.accessoryView = box;
    [alert layout];
    if (nameField) alert.window.initialFirstResponder = nameField;

    NSModalResponse response = [alert runModal];
    NSString *tag = _versionPopup.selectedItem.representedObject;
    _versionPopup = nil;
    if (response != NSAlertFirstButtonReturn || !tag) return nil;
    if (name) {
        NSString *typed = [nameField.stringValue stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceCharacterSet]];
        *name = typed.length ? typed : @"Fuzzy Macro";
    }
    return tag;
}

#pragma mark - Actions

- (void)newInstance:(id)sender {
    [self withReleases:^{
        NSString *name = self->_instances.count ? [NSString stringWithFormat:@"Fuzzy Macro %lu", (unsigned long)self->_instances.count + 1]
                                                : @"Fuzzy Macro";
        NSString *tag = [self pickVersion:@"New Instance" button:@"Create" current:nil name:&name];
        if (!tag) return;
        NSError *error = nil;
        FMInstance *instance = [self->_launcher createInstanceNamed:name error:&error];
        if (!instance) return [self alert:@"Couldn't create the instance" info:error.localizedDescription];
        [self reloadSelecting:instance.folder];
        [self work:^BOOL(FMProgress progress, NSError **error) {
            return [self->_launcher installRelease:tag into:instance progress:progress error:error];
        } done:^(BOOL ok) {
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
        NSArray *found = [self->_launcher findInstallationsWithProgress:progress];
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_scanning = NO;
            NSArray *added = found.count ? [self->_launcher adoptInstallations:found] : @[];
            NSString *message = @"No new Fuzzy Macro found on this Mac.";
            if (added.count) {
                [self reloadSelecting:[self selected].folder ?: [added.firstObject folder]];
                message = added.count == 1 ? @"Added the Fuzzy Macro found on this Mac."
                                           : [NSString stringWithFormat:@"Added %lu Fuzzy Macros found on this Mac.", (unsigned long)added.count];
                [self setStatus:message];
            }
            [self->_setup scanFinished:message];
        });
    });
}

- (void)showSetup:(id)sender {
    _setup.hidden = NO;
    [_setup refreshPermissions];
    [self refresh];
    [self findExisting];
}

- (void)finishSetup {
    NSMutableDictionary *settings = [_launcher settings];
    settings[@"setupDone"] = @YES;
    [_launcher saveSettings:settings];
    _setup.hidden = YES;
    [self refresh];
    [self pollLog];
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
    [self reloadSelecting:instance.folder];
}

- (void)play:(id)sender {
    FMInstance *instance = [self selected];
    if (_task && [_runningFolder isEqualToString:instance.folder]) return [self stop];
    // The macro won't start without its permissions, so Setup comes first.
    if (!_setup.ready) return [self showSetup:nil];
    if (_task) {
        return [self closeRunningMacro:@"Close and Launch" reason:@"Only one Fuzzy Macro can run at a time."
                                  then:^{ [self launch:instance]; }];
    }
    [self launch:instance];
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

- (void)launch:(FMInstance *)instance {
    __block NSString *python = nil, *addon = nil;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        NSString *found = nil;
        python = [self->_launcher pythonFor:instance replaceEnvironment:NO addonPath:&found progress:progress error:error];
        addon = found;
        return python != nil;
    } done:^(BOOL ok) {
        if (!ok) return;
        if (!FMChromeBlocked()) return [self start:instance python:python addon:addon];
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
                [self start:instance python:python addon:addon];
            }
        }];
    }];
}

- (void)start:(FMInstance *)instance python:(NSString *)python addon:(NSString *)addon {
    [[NSFileManager defaultManager] createFileAtPath:instance.logPath contents:nil attributes:nil];
    // Appending keeps the macro's next lines at the start of the log after Clear empties it.
    int logFile = open(instance.logPath.fileSystemRepresentation, O_WRONLY | O_APPEND);
    NSFileHandle *log = [[NSFileHandle alloc] initWithFileDescriptor:logFile closeOnDealloc:YES];
    NSTask *task = [NSTask new];
    task.launchPath = python;
    // -s leaves out packages the user installed for their own Python, so only the runtime's load.
    task.arguments = @[@"-s", @"main.py"];
    task.currentDirectoryPath = [instance.macroPath stringByAppendingPathComponent:@"src"];
    NSMutableDictionary *environment = [[NSProcessInfo processInfo].environment mutableCopy];
    environment[@"PYTHONUNBUFFERED"] = @"1";
    if (addon) environment[@"PYTHONPATH"] = addon;
    // The macro writes its run state here as it changes.
    _stateFile = [instance.path stringByAppendingPathComponent:@"run_state"];
    [[NSFileManager defaultManager] removeItemAtPath:_stateFile error:nil];
    environment[@"FUZZY_RUN_STATE_FILE"] = _stateFile;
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
    _runningFolder = instance.folder;
    _opened = NO;
    _notice = nil;
    _macroState = -1;
    [self reloadSelecting:instance.folder];
}

- (void)stop {
    NSTask *task = _task;
    if (_closing) return;
    _closing = YES;
    [self reloadSelecting:[self selected].folder];
    [task terminate];
    // The macro releases held keys before it exits. Force it after 10 seconds.
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 10 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{
        if (task.running) kill(task.processIdentifier, SIGKILL);
    });
}

- (void)macroEnded:(NSTask *)task {
    if (task != _task) return;
    _task = nil;
    _runningFolder = nil;
    _opened = _closing = NO;
    _macroState = -1;
    BOOL clean = task.terminationStatus == 0 || task.terminationReason == NSTaskTerminationReasonUncaughtSignal;
    _notice = clean ? nil : @"Stopped with an error. The log shows what happened.";
    [self reloadSelecting:[self selected].folder];
    void (^then)(void) = _afterClose;
    _afterClose = nil;
    if (then) then();
}

- (BOOL)shouldQuit {
    if (!_task) return YES;
    NSAlert *alert = FMAlert();
    alert.messageText = @"Fuzzy Macro is still running";
    alert.informativeText = @"It keeps running after the launcher quits.";
    [alert addButtonWithTitle:@"Quit"];
    [alert addButtonWithTitle:@"Cancel"];
    return [alert runModal] == NSAlertFirstButtonReturn;
}

- (void)changeVersion:(id)sender {
    FMInstance *instance = [self selected];
    [self withReleases:^{
        NSString *tag = [self pickVersion:[NSString stringWithFormat:@"Change the version of “%@”", instance.name]
                                   button:@"Install" current:instance.version name:NULL];
        if (!tag) return;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            return [self->_launcher installRelease:tag into:instance progress:progress error:error];
        } done:nil];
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
    [alert addButtonWithTitle:@"Repair Environment"];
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
    alert.informativeText = [NSString stringWithFormat:@"It's on %@ now.%@ Your profiles and patterns are kept.",
                             instance.version, release.beta ? @" This is a beta." : @""];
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

// The whole log file, not just the end the window shows.
- (void)copyLog:(id)sender {
    NSData *data = [NSData dataWithContentsOfFile:[self selected].logPath];
    NSString *text = data.length ? [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding] : nil;
    if (!text) return [self alert:@"Nothing to copy" info:@"The log is empty. Launch Fuzzy Macro first."];
    [[NSPasteboard generalPasteboard] clearContents];
    [[NSPasteboard generalPasteboard] setString:text forType:NSPasteboardTypeString];
    _copyButton.title = @"Copied";
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 1.5 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{ self->_copyButton.title = @"Copy"; });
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
    NSSavePanel *panel = [NSSavePanel savePanel];
    panel.nameFieldStringValue = [NSString stringWithFormat:@"fuzzy_debug_%d.zip", (int)[NSDate date].timeIntervalSince1970];
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse response) {
        if (response != NSModalResponseOK) return;
        NSURL *url = panel.URL;
        [self work:^BOOL(FMProgress progress, NSError **error) {
            progress(-1, @"Exporting debug folder");
            return [self->_launcher exportDebugFor:instance to:url.path error:error];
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

#pragma mark - Log and window

- (void)tick:(NSTimer *)timer {
    [self pollLog];
    [self probeWindow];
    [self readMacroState];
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

    NSTextStorage *storage = _logView.textStorage;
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
    NSColor *color = FMText;
    if (!text.length && fresh) {
        text = @"Nothing logged yet.";
        color = FMDim;
        _logEmpty = YES;
    } else if (_logEmpty && text.length) {
        fresh = YES;
        _logEmpty = NO;
    }
    NSAttributedString *added = [[NSAttributedString alloc] initWithString:text attributes:@{
        NSFontAttributeName: [NSFont userFixedPitchFontOfSize:11.5], NSForegroundColorAttributeName: color}];
    if (fresh) [storage setAttributedString:added];
    else [storage appendAttributedString:added];
    // Keep the view light: drop the oldest quarter once the log grows past 400K characters.
    if (storage.length > 400000) [storage deleteCharactersInRange:NSMakeRange(0, 100000)];
    if (atEnd) {
        [self fitLog];
        [_logView scrollRangeToVisible:NSMakeRange(storage.length, 0)];
    }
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
    return [FMRowView new];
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
    [self refresh];
    [self pollLog];
}

- (BOOL)selectionShouldChangeInTableView:(NSTableView *)tableView {
    return !_busy && _setup.hidden;
}

@end
