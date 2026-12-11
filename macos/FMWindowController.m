#import "FMWindowController.h"
#import <QuartzCore/QuartzCore.h>
#import "FMLauncher.h"
#include <signal.h>

// The macro's own dark theme and its Poppins type, so both feel like one product.
static NSColor *FMColor(uint32_t rgb, CGFloat alpha) {
    return [NSColor colorWithSRGBRed:((rgb >> 16) & 255) / 255.0 green:((rgb >> 8) & 255) / 255.0
                                blue:(rgb & 255) / 255.0 alpha:alpha];
}
#define FMBackground FMColor(0x121212, 1)
#define FMSurface FMColor(0x1E1E1E, 1)
#define FMSurfaceHover FMColor(0x2C2C2C, 1)
#define FMBorder FMColor(0x333333, 1)
#define FMText FMColor(0xE0E0E0, 1)
#define FMDim FMColor(0xA0A0A0, 1)
#define FMHoney FMColor(0xAB8062, 1)
#define FMHoneyHover FMColor(0xCD9975, 1)
#define FMDanger FMColor(0xF04747, 1)

static NSFont *FMType(NSString *weight, CGFloat size) {
    NSFont *font = [NSFont fontWithName:[@"Poppins-" stringByAppendingString:weight] size:size];
    return font ?: ([weight isEqualToString:@"Regular"] ? [NSFont systemFontOfSize:size] : [NSFont boldSystemFontOfSize:size]);
}

static NSTextField *FMLabel(NSString *text, CGFloat size, NSString *weight, NSColor *color) {
    NSTextField *label = [NSTextField labelWithString:text];
    label.font = FMType(weight, size);
    label.textColor = color;
    label.lineBreakMode = NSLineBreakByTruncatingTail;
    label.translatesAutoresizingMaskIntoConstraints = NO;
    return label;
}

// Alerts are dark too, on every macOS version.
static NSAlert *FMAlert(void) {
    NSAlert *alert = [NSAlert new];
    alert.window.appearance = [NSAppearance appearanceNamed:NSAppearanceNameVibrantDark];
    return alert;
}

// macOS 27 can stop Chrome from reading its own files when it's started through this app, unless the app
// has Google Chrome turned on under Files & Folders. Chrome then quits without a window and macOS shows
// no prompt, so Launch checks first. Reading the folder fails with "not permitted" while the switch is off.
static BOOL FMChromeBlocked(void) {
    NSString *folder = [NSHomeDirectory() stringByAppendingPathComponent:@"Library/Application Support/Google/Chrome"];
    NSFileManager *files = [NSFileManager defaultManager];
    if (![files fileExistsAtPath:folder]) return NO;
    NSError *error = nil;
    [files contentsOfDirectoryAtPath:folder error:&error];
    return error.code == NSFileReadNoPermissionError;
}

typedef NS_ENUM(NSInteger, FMButtonStyle) { FMButtonQuiet, FMButtonPrimary, FMButtonDangerous };

// Every button in the window. Primary is the honey Launch button, which turns red while the macro runs.
@interface FMButton : NSButton
@property (nonatomic) FMButtonStyle style;
@property (nonatomic) BOOL running;
@end

@implementation FMButton {
    BOOL _hover;
}

- (instancetype)initWithTitle:(NSString *)title style:(FMButtonStyle)style target:(id)target action:(SEL)action {
    if ((self = [super init])) {
        _style = style;
        self.bordered = NO;
        self.wantsLayer = YES;
        self.focusRingType = NSFocusRingTypeNone;
        self.layer.cornerRadius = style == FMButtonPrimary ? 10 : 8;
        self.layer.borderWidth = style == FMButtonPrimary ? 0 : 1;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        self.target = target;
        self.action = action;
        self.title = title;
        [self addTrackingArea:[[NSTrackingArea alloc] initWithRect:NSZeroRect
            options:NSTrackingMouseEnteredAndExited | NSTrackingActiveAlways | NSTrackingInVisibleRect owner:self userInfo:nil]];
    }
    return self;
}

- (void)restyle {
    NSColor *fill, *ink, *border = FMBorder;
    if (_style == FMButtonPrimary) {
        BOOL lit = _hover && self.enabled;
        fill = _running ? (lit ? FMColor(0xF46A6A, 1) : FMDanger) : (lit ? FMHoneyHover : FMHoney);
        ink = _running ? [NSColor whiteColor] : FMBackground;
    } else {
        fill = _hover && self.enabled ? FMSurfaceHover : FMSurface;
        ink = _style == FMButtonDangerous ? FMDanger : FMText;
    }
    if (self.isHighlighted) fill = [fill blendedColorWithFraction:0.2 ofColor:[NSColor blackColor]] ?: fill;
    self.layer.backgroundColor = fill.CGColor;
    self.layer.borderColor = border.CGColor;
    NSMutableParagraphStyle *center = [NSMutableParagraphStyle new];
    center.alignment = NSTextAlignmentCenter;
    self.attributedTitle = [[NSAttributedString alloc] initWithString:self.title attributes:@{
        NSFontAttributeName: FMType(_style == FMButtonPrimary ? @"SemiBold" : @"Medium", _style == FMButtonPrimary ? 17 : 13),
        NSForegroundColorAttributeName: ink,
        NSParagraphStyleAttributeName: center,
    }];
}

- (void)setTitle:(NSString *)title { [super setTitle:title]; [self restyle]; }
- (void)setRunning:(BOOL)running { _running = running; [self restyle]; }
- (void)setHighlighted:(BOOL)highlighted { [super setHighlighted:highlighted]; [self restyle]; }
- (void)setEnabled:(BOOL)enabled {
    [super setEnabled:enabled];
    self.alphaValue = enabled ? 1 : 0.4;
    [self restyle];
}
- (void)mouseEntered:(NSEvent *)event { _hover = YES; [self restyle]; }
- (void)mouseExited:(NSEvent *)event { _hover = NO; [self restyle]; }
- (BOOL)acceptsFirstMouse:(NSEvent *)event { return YES; }
- (void)resetCursorRects { [self addCursorRect:self.bounds cursor:[NSCursor pointingHandCursor]]; }
- (NSSize)intrinsicContentSize { return NSMakeSize(NSViewNoIntrinsicMetric, _style == FMButtonPrimary ? 54 : 38); }
@end

// A thin bar in the macro's honey colour. Indeterminate shows a segment sliding across.
@interface FMProgressBar : NSView
@property (nonatomic) double doubleValue;
@property (nonatomic) BOOL indeterminate;
- (void)startAnimation:(id)sender;
- (void)stopAnimation:(id)sender;
@end

@implementation FMProgressBar {
    CALayer *_fill;
}

- (instancetype)init {
    if ((self = [super init])) {
        self.wantsLayer = YES;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        self.layer.backgroundColor = FMSurfaceHover.CGColor;
        self.layer.cornerRadius = 3;
        self.layer.masksToBounds = YES;
        _fill = [CALayer layer];
        _fill.backgroundColor = FMHoney.CGColor;
        _fill.cornerRadius = 3;
        [self.layer addSublayer:_fill];
    }
    return self;
}

- (NSSize)intrinsicContentSize { return NSMakeSize(NSViewNoIntrinsicMetric, 6); }

- (void)layout {
    [super layout];
    CGFloat width = self.bounds.size.width, height = self.bounds.size.height;
    [CATransaction begin];
    [CATransaction setDisableActions:YES];
    _fill.frame = CGRectMake(0, 0, _indeterminate ? width * 0.3 : width * MIN(MAX(_doubleValue, 0), 100) / 100, height);
    [CATransaction commit];
}

- (void)setDoubleValue:(double)value { _doubleValue = value; [self setNeedsLayout:YES]; }
- (void)setIndeterminate:(BOOL)indeterminate { _indeterminate = indeterminate; [self setNeedsLayout:YES]; }

- (void)startAnimation:(id)sender {
    if ([_fill animationForKey:@"slide"]) return;
    CGFloat width = self.bounds.size.width;
    CABasicAnimation *slide = [CABasicAnimation animationWithKeyPath:@"position.x"];
    slide.fromValue = @(-width * 0.15);
    slide.toValue = @(width * 1.15);
    slide.duration = 1.3;
    slide.repeatCount = HUGE_VALF;
    [_fill addAnimation:slide forKey:@"slide"];
}

- (void)stopAnimation:(id)sender { [_fill removeAnimationForKey:@"slide"]; }
@end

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
    NSTextField *_title, *_subtitle, *_status;
    FMButton *_play;
    FMButton *_newButton, *_addButton, *_removeButton;
    NSArray<FMButton *> *_actions;
    NSView *_actionGrid;
    FMButton *_logButton;
    FMProgressBar *_progress;
    BOOL _busy;
    NSTask *_task;
    NSString *_runningFolder;
    // The version picker while it is open.
    NSPopUpButton *_versionPopup;
    NSString *_pickerCurrent;
}

- (instancetype)init {
    NSWindow *window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, 900, 540)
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
        [self findExisting];
    }
    return self;
}

#pragma mark - Layout

- (NSView *)panel:(NSColor *)color {
    NSView *view = [NSView new];
    view.wantsLayer = YES;
    view.layer.backgroundColor = color.CGColor;
    view.translatesAutoresizingMaskIntoConstraints = NO;
    return view;
}

- (void)buildInterface {
    NSView *content = self.window.contentView;

    NSView *sidebar = [self panel:FMSurface];
    NSView *divider = [self panel:FMBorder];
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

    _logButton = [[FMButton alloc] initWithTitle:@"Open Log" style:FMButtonQuiet target:self action:@selector(openLog:)];
    FMButton *change = [[FMButton alloc] initWithTitle:@"Change Version…" style:FMButtonQuiet target:self action:@selector(changeVersion:)];
    FMButton *repair = [[FMButton alloc] initWithTitle:@"Repair" style:FMButtonQuiet target:self action:@selector(repair:)];
    FMButton *folder = [[FMButton alloc] initWithTitle:@"Open Folder" style:FMButtonQuiet target:self action:@selector(openFolder:)];
    FMButton *rename = [[FMButton alloc] initWithTitle:@"Rename…" style:FMButtonQuiet target:self action:@selector(rename:)];
    _removeButton = [[FMButton alloc] initWithTitle:@"Delete…" style:FMButtonDangerous target:self action:@selector(delete:)];
    FMButton *remove = _removeButton;
    _actions = @[change, repair, folder, _logButton, rename, remove];
    NSStackView *top = [NSStackView stackViewWithViews:@[change, repair, folder]];
    NSStackView *bottom = [NSStackView stackViewWithViews:@[_logButton, rename, remove]];
    for (NSStackView *row in @[top, bottom]) {
        row.spacing = 10;
        row.distribution = NSStackViewDistributionFillEqually;
    }
    NSStackView *grid = [NSStackView stackViewWithViews:@[top, bottom]];
    grid.orientation = NSUserInterfaceLayoutOrientationVertical;
    grid.spacing = 10;
    grid.alignment = NSLayoutAttributeLeading;
    grid.translatesAutoresizingMaskIntoConstraints = NO;
    _actionGrid = grid;

    _status = FMLabel(@"", 12, @"Regular", FMDim);
    _progress = [FMProgressBar new];
    _progress.hidden = YES;

    for (NSView *view in @[sidebar, divider, header, scroll, _newButton, _addButton, _title, _subtitle, _play, grid, _progress, _status]) {
        [content addSubview:view];
    }
    NSLayoutXAxisAnchor *left = divider.trailingAnchor;
    [NSLayoutConstraint activateConstraints:@[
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

        [_title.topAnchor constraintEqualToAnchor:content.topAnchor constant:62],
        [_title.leadingAnchor constraintEqualToAnchor:left constant:44],
        [_title.trailingAnchor constraintLessThanOrEqualToAnchor:content.trailingAnchor constant:-44],
        [_subtitle.topAnchor constraintEqualToAnchor:_title.bottomAnchor constant:2],
        [_subtitle.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [_subtitle.trailingAnchor constraintLessThanOrEqualToAnchor:content.trailingAnchor constant:-44],
        [_play.topAnchor constraintEqualToAnchor:_subtitle.bottomAnchor constant:34],
        [_play.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [_play.widthAnchor constraintEqualToConstant:260],
        [grid.topAnchor constraintEqualToAnchor:_play.bottomAnchor constant:28],
        [grid.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [grid.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [top.widthAnchor constraintEqualToAnchor:grid.widthAnchor],
        [bottom.widthAnchor constraintEqualToAnchor:grid.widthAnchor],

        [_status.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [_status.trailingAnchor constraintLessThanOrEqualToAnchor:content.trailingAnchor constant:-44],
        [_status.bottomAnchor constraintEqualToAnchor:content.bottomAnchor constant:-26],
        [_progress.leadingAnchor constraintEqualToAnchor:_title.leadingAnchor],
        [_progress.trailingAnchor constraintEqualToAnchor:content.trailingAnchor constant:-44],
        [_progress.bottomAnchor constraintEqualToAnchor:_status.topAnchor constant:-10],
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

- (void)refresh {
    FMInstance *instance = [self selected];
    BOOL running = _task && instance && [_runningFolder isEqualToString:instance.folder];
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
    _play.hidden = _actionGrid.hidden = !(supported && instance);
    _play.title = running ? @"Close" : @"Launch";
    _play.running = running;
    _play.enabled = supported && instance && !_busy && (!_task || running);
    // The log stays readable while the macro runs.
    BOOL hasLog = instance && [[NSFileManager defaultManager] fileExistsAtPath:instance.logPath];
    for (FMButton *button in _actions) {
        button.enabled = button == _logButton ? hasLog : supported && instance && !_busy && !running;
    }
    _newButton.enabled = _addButton.enabled = supported && !_busy;
    // An instance for a copy the user already had only forgets it; the files stay.
    _removeButton.title = instance.externalPath ? @"Remove…" : @"Delete…";
}

- (void)setStatus:(NSString *)message {
    _status.stringValue = message ?: @"";
}

#pragma mark - Background work

// Runs work off the main thread with the window locked, showing its progress.
- (void)work:(BOOL (^)(FMProgress progress, NSError **error))work done:(void (^)(BOOL ok))done {
    _busy = YES;
    [self refresh];
    FMProgress progress = ^(double fraction, NSString *message) {
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_progress.hidden = NO;
            self->_progress.indeterminate = fraction < 0;
            if (fraction < 0) [self->_progress startAnimation:nil];
            else self->_progress.doubleValue = fraction * 100;
            [self setStatus:message];
        });
    };
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        NSError *error = nil;
        BOOL ok = work(progress, &error);
        dispatch_async(dispatch_get_main_queue(), ^{
            self->_busy = NO;
            [self->_progress stopAnimation:nil];
            self->_progress.hidden = YES;
            [self setStatus:@""];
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

// Fuzzy Macro folders already on this Mac show up on their own, once each.
- (void)findExisting {
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSArray *found = [self->_launcher findInstallations];
        dispatch_async(dispatch_get_main_queue(), ^{
            if (!found.count) return;
            NSArray *added = [self->_launcher adoptInstallations:found];
            if (!added.count) return;
            [self reloadSelecting:[self selected].folder ?: [added.firstObject folder]];
            [self setStatus:added.count == 1 ? @"Found a Fuzzy Macro on this Mac and added it."
                                             : [NSString stringWithFormat:@"Found %lu copies of Fuzzy Macro on this Mac and added them.", (unsigned long)added.count]];
        });
    });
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
    if (_task) return [self stop];
    FMInstance *instance = [self selected];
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
    NSFileHandle *log = [NSFileHandle fileHandleForWritingAtPath:instance.logPath];
    NSTask *task = [NSTask new];
    task.launchPath = python;
    // -s leaves out packages the user installed for their own Python, so only the runtime's load.
    task.arguments = @[@"-s", @"main.py"];
    task.currentDirectoryPath = [instance.macroPath stringByAppendingPathComponent:@"src"];
    NSMutableDictionary *environment = [[NSProcessInfo processInfo].environment mutableCopy];
    environment[@"PYTHONUNBUFFERED"] = @"1";
    if (addon) environment[@"PYTHONPATH"] = addon;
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
    [self setStatus:@"Fuzzy Macro is running."];
    [self reloadSelecting:instance.folder];
}

- (void)stop {
    NSTask *task = _task;
    [self setStatus:@"Closing Fuzzy Macro…"];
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
    BOOL clean = task.terminationStatus == 0 || task.terminationReason == NSTaskTerminationReasonUncaughtSignal;
    [self setStatus:clean ? @"Fuzzy Macro closed." : @"Fuzzy Macro stopped with an error. Open Log shows what happened."];
    [self reloadSelecting:[self selected].folder];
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

- (void)repair:(id)sender {
    FMInstance *instance = [self selected];
    if (_task) return [self alert:@"Close Fuzzy Macro first" info:@"Every copy of Fuzzy Macro uses the Python environment Repair replaces."];
    NSAlert *confirm = FMAlert();
    confirm.messageText = [NSString stringWithFormat:@"Repair “%@”?", instance.name];
    confirm.informativeText = @"Repair installs this version's files again and replaces fuzzy-macro-env in your home folder, the Python "
                              "environment every copy of Fuzzy Macro uses. The old one goes to the Trash. Your profiles and patterns are kept.";
    [confirm addButtonWithTitle:@"Repair"];
    [confirm addButtonWithTitle:@"Cancel"];
    if ([confirm runModal] != NSAlertFirstButtonReturn) return;
    [self work:^BOOL(FMProgress progress, NSError **error) {
        NSString *version = instance.version;
        if (!version) {
            if (error) *error = [NSError errorWithDomain:@"FuzzyMacroLauncher" code:1 userInfo:@{
                NSLocalizedDescriptionKey: @"Can't tell which version this instance has. Use Change Version to install one."}];
            return NO;
        }
        return [self->_launcher installRelease:version into:instance progress:progress error:error]
            && [self->_launcher pythonFor:instance replaceEnvironment:YES addonPath:NULL progress:progress error:error];
    } done:^(BOOL ok) {
        if (ok) [self setStatus:@"Repaired."];
    }];
}

- (void)openFolder:(id)sender {
    [[NSWorkspace sharedWorkspace] openFile:[self selected].macroPath];
}

- (void)openLog:(id)sender {
    [[NSWorkspace sharedWorkspace] openFile:[self selected].logPath];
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
    if (_task && [_runningFolder isEqualToString:instance.folder]) version = [version stringByAppendingString:@" · Running"];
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
}

- (BOOL)selectionShouldChangeInTableView:(NSTableView *)tableView {
    return !_busy;
}

@end
