#import "FMSetupView.h"
#import "FMPermissions.h"
#import "FMStyle.h"

// Text wraps to the width it has, which is only known once the view holding it is laid out. Says whether any
// changed, so the view lays out again.
static BOOL FMWrap(NSArray<NSTextField *> *labels) {
    BOOL changed = NO;
    for (NSTextField *label in labels) {
        CGFloat width = label.frame.size.width;
        if (width > 0 && label.preferredMaxLayoutWidth != width) {
            label.preferredMaxLayoutWidth = width;
            changed = YES;
        }
    }
    return changed;
}

// Lays the sections out from the top of the scroll view. The scroll view lays it out after the page, so it
// wraps its own text.
@interface FMSetupDocument : NSView
@property (strong) NSArray<NSTextField *> *wrapping;
@end
@implementation FMSetupDocument
- (BOOL)isFlipped { return YES; }
- (void)layout {
    [super layout];
    if (FMWrap(self.wrapping)) [super layout];
}
@end

@implementation FMSetupView {
    NSArray<FMPermission *> *_permissions;
    NSMutableArray<NSView *> *_dots;
    NSMutableArray<FMButton *> *_buttons;
    NSMutableArray<NSTextField *> *_allowed, *_steps, *_wrapping;
    // Where the next row hangs from, while a row's steps show and once they hide.
    NSMutableArray<NSLayoutConstraint *> *_open, *_closed;
    NSTextField *_intro, *_scanMessage;
    FMProgressBar *_scanBar;
    NSLayoutConstraint *_scanning, *_scanned;
    FMButton *_doneButton;
}

- (instancetype)init {
    if ((self = [super init])) {
        self.wantsLayer = YES;
        self.layer.backgroundColor = FMBackground.CGColor;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        [self build];
        [self refreshPermissions];
    }
    return self;
}

// Text that wraps to the width it's given once the page is laid out. Until then it has no width, and on one
// line it would stretch the window.
- (NSTextField *)wrapping:(NSString *)text size:(CGFloat)size color:(NSColor *)color {
    NSTextField *label = FMLabel(text, size, @"Regular", color);
    label.lineBreakMode = NSLineBreakByWordWrapping;
    label.maximumNumberOfLines = 0;
    label.preferredMaxLayoutWidth = 300;
    [label setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];
    [_wrapping addObject:label];
    return label;
}

- (NSView *)box {
    NSView *box = FMPanel(FMSurface);
    box.layer.cornerRadius = 8;
    box.layer.borderWidth = 1;
    box.layer.borderColor = FMBorder.CGColor;
    return box;
}

- (void)build {
    _wrapping = [NSMutableArray array];
    NSTextField *title = FMLabel(@"Set up", 30, @"SemiBold", FMText);
    _intro = [self wrapping:@"" size:14 color:FMDim];

    NSTextField *permissionsHeader = FMLabel(@"Permissions", 12, @"Medium", FMDim);
    NSView *panel = [self box];
    _permissions = FMPermissions();
    _dots = [NSMutableArray array];
    _buttons = [NSMutableArray array];
    _allowed = [NSMutableArray array];
    _steps = [NSMutableArray array];
    _open = [NSMutableArray array];
    _closed = [NSMutableArray array];
    // Each row hangs from the one above it, with a line between. The steps show only until it's allowed, and the
    // row closes up when they hide: what comes next hangs from the steps while they show, or else from the detail.
    NSTextField *aboveDetail = nil, *aboveSteps = nil;
    for (NSUInteger i = 0; i <= _permissions.count; i++) {
        NSView *line = FMPanel(FMBorder);
        if (aboveDetail) {
            BOOL last = i == _permissions.count;
            NSLayoutYAxisAnchor *next = last ? panel.bottomAnchor : line.topAnchor;
            if (!last) {
                [panel addSubview:line];
                [NSLayoutConstraint activateConstraints:@[
                    [line.leadingAnchor constraintEqualToAnchor:panel.leadingAnchor],
                    [line.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
                    [line.heightAnchor constraintEqualToConstant:1],
                ]];
            }
            [_open addObject:[next constraintEqualToAnchor:aboveSteps.bottomAnchor constant:14]];
            [_closed addObject:[next constraintEqualToAnchor:aboveDetail.bottomAnchor constant:14]];
        }
        if (i == _permissions.count) break;

        FMPermission *permission = _permissions[i];
        NSView *dot = FMPanel(FMIdle);
        dot.layer.cornerRadius = 4;
        // The tag follows the name in the same text, so a long name wraps instead of being cut off.
        NSTextField *name = [self wrapping:@"" size:15 color:FMText];
        NSMutableAttributedString *heading = [[NSMutableAttributedString alloc] initWithString:permission.name attributes:@{
            NSFontAttributeName: FMType(@"Medium", 15), NSForegroundColorAttributeName: FMText}];
        [heading appendAttributedString:[[NSAttributedString alloc] initWithString:permission.required ? @"   Required" : @"   Optional" attributes:@{
            NSFontAttributeName: FMType(@"Medium", 11), NSForegroundColorAttributeName: permission.required ? FMHoney : FMDim}]];
        name.attributedStringValue = heading;
        NSTextField *detail = [self wrapping:permission.detail size:12 color:FMDim];
        NSTextField *steps = [self wrapping:permission.steps size:12 color:FMText];
        FMButton *button = [[FMButton alloc] initWithTitle:@"Allow" style:FMButtonQuiet target:self action:@selector(allow:)];
        button.compact = YES;
        button.tag = (NSInteger)i;
        NSTextField *allowed = FMLabel(@"Allowed", 13, @"Medium", FMLive);
        [_dots addObject:dot];
        [_buttons addObject:button];
        [_allowed addObject:allowed];
        [_steps addObject:steps];

        [button setContentHuggingPriority:NSLayoutPriorityRequired forOrientation:NSLayoutConstraintOrientationHorizontal];
        for (NSView *view in @[dot, name, detail, steps, button, allowed]) [panel addSubview:view];
        [NSLayoutConstraint activateConstraints:@[
            [dot.leadingAnchor constraintEqualToAnchor:panel.leadingAnchor constant:18],
            [dot.widthAnchor constraintEqualToConstant:8],
            [dot.heightAnchor constraintEqualToConstant:8],
            [dot.centerYAnchor constraintEqualToAnchor:name.firstBaselineAnchor constant:-5],
            [name.leadingAnchor constraintEqualToAnchor:dot.trailingAnchor constant:12],
            [name.topAnchor constraintEqualToAnchor:aboveDetail ? line.bottomAnchor : panel.topAnchor constant:14],
            [name.trailingAnchor constraintEqualToAnchor:button.leadingAnchor constant:-20],
            [detail.leadingAnchor constraintEqualToAnchor:name.leadingAnchor],
            [detail.topAnchor constraintEqualToAnchor:name.bottomAnchor constant:2],
            [detail.trailingAnchor constraintEqualToAnchor:name.trailingAnchor],
            [steps.leadingAnchor constraintEqualToAnchor:name.leadingAnchor],
            [steps.topAnchor constraintEqualToAnchor:detail.bottomAnchor constant:6],
            [steps.trailingAnchor constraintEqualToAnchor:detail.trailingAnchor],
            [button.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor constant:-16],
            [button.widthAnchor constraintGreaterThanOrEqualToConstant:84],
            [button.topAnchor constraintEqualToAnchor:name.topAnchor constant:2],
            [allowed.trailingAnchor constraintEqualToAnchor:button.trailingAnchor constant:-6],
            [allowed.centerYAnchor constraintEqualToAnchor:button.centerYAnchor],
        ]];
        aboveDetail = detail;
        aboveSteps = steps;
    }

    // Fuzzy Macro folders the user already has, found and added as instances. The bar shows only while it looks.
    NSTextField *scanHeader = FMLabel(@"Fuzzy Macro on this Mac", 12, @"Medium", FMDim);
    NSView *scanBox = [self box];
    NSTextField *scanAbout = [self wrapping:@"The launcher adds the Fuzzy Macro folders it finds in Desktop, Documents, Downloads, Applications and your "
                                             "home folder. They run from where they are, so nothing is moved or copied."
                                       size:12 color:FMDim];
    _scanBar = [FMProgressBar new];
    _scanMessage = [self wrapping:@"" size:13 color:FMText];
    for (NSView *view in @[scanAbout, _scanBar, _scanMessage]) [scanBox addSubview:view];
    _scanBar.hidden = YES;
    _scanning = [_scanMessage.topAnchor constraintEqualToAnchor:_scanBar.bottomAnchor constant:10];
    _scanned = [_scanMessage.topAnchor constraintEqualToAnchor:scanAbout.bottomAnchor constant:10];
    _scanned.active = YES;
    [NSLayoutConstraint activateConstraints:@[
        [scanAbout.topAnchor constraintEqualToAnchor:scanBox.topAnchor constant:14],
        [scanAbout.leadingAnchor constraintEqualToAnchor:scanBox.leadingAnchor constant:18],
        [scanAbout.trailingAnchor constraintEqualToAnchor:scanBox.trailingAnchor constant:-18],
        [_scanBar.topAnchor constraintEqualToAnchor:scanAbout.bottomAnchor constant:12],
        [_scanBar.leadingAnchor constraintEqualToAnchor:scanAbout.leadingAnchor],
        [_scanBar.trailingAnchor constraintEqualToAnchor:scanAbout.trailingAnchor],
        [_scanMessage.leadingAnchor constraintEqualToAnchor:scanAbout.leadingAnchor],
        [_scanMessage.trailingAnchor constraintEqualToAnchor:scanAbout.trailingAnchor],
        [scanBox.bottomAnchor constraintEqualToAnchor:_scanMessage.bottomAnchor constant:14],
    ]];

    _doneButton = [[FMButton alloc] initWithTitle:@"Done" style:FMButtonPrimary target:self action:@selector(finish:)];

    // The sections scroll when the window is too short for them. The title and Done stay put.
    NSScrollView *scroll = [NSScrollView new];
    scroll.hasVerticalScroller = YES;
    scroll.autohidesScrollers = YES;
    scroll.drawsBackground = NO;
    scroll.translatesAutoresizingMaskIntoConstraints = NO;
    FMSetupDocument *document = [FMSetupDocument new];
    document.translatesAutoresizingMaskIntoConstraints = NO;
    document.wrapping = _wrapping;
    scroll.documentView = document;
    for (NSView *view in @[permissionsHeader, panel, scanHeader, scanBox]) [document addSubview:view];

    for (NSView *view in @[title, _intro, scroll, _doneButton]) [self addSubview:view];
    NSClipView *clip = scroll.contentView;
    [NSLayoutConstraint activateConstraints:@[
        [title.topAnchor constraintEqualToAnchor:self.topAnchor constant:62],
        [title.leadingAnchor constraintEqualToAnchor:self.leadingAnchor constant:44],
        [_intro.topAnchor constraintEqualToAnchor:title.bottomAnchor constant:2],
        [_intro.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_intro.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [scroll.topAnchor constraintEqualToAnchor:_intro.bottomAnchor constant:14],
        [scroll.leadingAnchor constraintEqualToAnchor:self.leadingAnchor],
        [scroll.trailingAnchor constraintEqualToAnchor:self.trailingAnchor],
        [scroll.bottomAnchor constraintEqualToAnchor:_doneButton.topAnchor constant:-18],
        [document.topAnchor constraintEqualToAnchor:clip.topAnchor],
        [document.leadingAnchor constraintEqualToAnchor:clip.leadingAnchor],
        [document.widthAnchor constraintEqualToAnchor:clip.widthAnchor],
        [permissionsHeader.topAnchor constraintEqualToAnchor:document.topAnchor constant:10],
        [permissionsHeader.leadingAnchor constraintEqualToAnchor:document.leadingAnchor constant:44],
        [panel.topAnchor constraintEqualToAnchor:permissionsHeader.bottomAnchor constant:8],
        [panel.leadingAnchor constraintEqualToAnchor:permissionsHeader.leadingAnchor],
        [panel.trailingAnchor constraintEqualToAnchor:document.trailingAnchor constant:-44],
        [scanHeader.topAnchor constraintEqualToAnchor:panel.bottomAnchor constant:24],
        [scanHeader.leadingAnchor constraintEqualToAnchor:permissionsHeader.leadingAnchor],
        [scanBox.topAnchor constraintEqualToAnchor:scanHeader.bottomAnchor constant:8],
        [scanBox.leadingAnchor constraintEqualToAnchor:permissionsHeader.leadingAnchor],
        [scanBox.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
        [scanBox.bottomAnchor constraintEqualToAnchor:document.bottomAnchor constant:-4],
        [_doneButton.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [_doneButton.bottomAnchor constraintEqualToAnchor:self.bottomAnchor constant:-28],
        [_doneButton.widthAnchor constraintEqualToConstant:160],
    ]];
}

- (void)layout {
    [super layout];
    if (FMWrap(@[_intro])) [super layout];
}

- (BOOL)ready {
    for (FMPermission *permission in _permissions) {
        if (permission.required && !permission.granted) return NO;
    }
    return YES;
}

- (void)refreshPermissions {
    NSUInteger missing = 0;
    for (NSUInteger i = 0; i < _permissions.count; i++) {
        FMPermission *permission = _permissions[i];
        BOOL granted = permission.granted;
        if (permission.required && !granted) missing++;
        _dots[i].layer.backgroundColor = (granted ? FMLive : permission.required ? FMHoney : FMIdle).CGColor;
        _buttons[i].hidden = granted;
        NSString *text = granted ? permission.reminder : permission.steps;
        _steps[i].hidden = !text;
        if (text && ![_steps[i].stringValue isEqualToString:text]) _steps[i].stringValue = text;
        [self use:text ? _open[i] : _closed[i] over:text ? _closed[i] : _open[i]];
        [self title:_buttons[i] to:permission.prompts ? @"Allow" : @"Open Settings"];
        _allowed[i].hidden = !granted;
    }
    _intro.stringValue = !missing ? @"Fuzzy Macro has every permission it needs."
                       : missing == 1 ? @"Fuzzy Macro can't run until you allow the one marked Required."
                                      : @"Fuzzy Macro can't run until you allow the ones marked Required.";
    // Leaving early is fine, and Launch comes back here until they're allowed.
    [self title:_doneButton to:missing ? @"Finish Later" : @"Done"];
}

// These run twice a second while the page shows, so they only touch what changed.
- (void)title:(FMButton *)button to:(NSString *)title {
    if (![button.title isEqualToString:title]) button.title = title;
}

- (void)use:(NSLayoutConstraint *)on over:(NSLayoutConstraint *)off {
    if (on.active) return;
    off.active = NO;
    on.active = YES;
}

- (void)allow:(FMButton *)button {
    [_permissions[button.tag] request];
}

- (void)finish:(id)sender {
    if (self.done) self.done();
}

- (void)scanProgress:(double)fraction message:(NSString *)message {
    _scanBar.hidden = NO;
    [self use:_scanning over:_scanned];
    _scanBar.indeterminate = NO;
    _scanBar.doubleValue = fraction * 100;
    _scanMessage.stringValue = [message stringByAppendingString:@"…"];
    _scanMessage.textColor = FMDim;
    _doneButton.enabled = NO;
}

- (void)scanFinished:(NSString *)message {
    _scanBar.hidden = YES;
    [self use:_scanned over:_scanning];
    _scanMessage.stringValue = message;
    _scanMessage.textColor = FMText;
    _doneButton.enabled = YES;
}

@end
