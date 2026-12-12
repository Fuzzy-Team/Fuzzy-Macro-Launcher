#import "FMSetupView.h"
#import "FMPermissions.h"
#import "FMStyle.h"

@implementation FMSetupView {
    NSArray<FMPermission *> *_permissions;
    NSMutableArray<NSView *> *_dots;
    NSMutableArray<FMButton *> *_buttons;
    NSMutableArray<NSTextField *> *_allowed, *_details;
    NSTextField *_intro, *_scanHeader, *_scanMessage;
    FMProgressBar *_scanBar;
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

- (void)build {
    NSTextField *title = FMLabel(@"Set up", 30, @"SemiBold", FMText);
    _intro = FMLabel(@"", 14, @"Regular", FMDim);
    _intro.lineBreakMode = NSLineBreakByWordWrapping;
    _intro.maximumNumberOfLines = 0;
    // Until the page is laid out the text has no width to wrap to, and on one line it would stretch the window.
    _intro.preferredMaxLayoutWidth = 400;
    [_intro setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];

    NSView *panel = FMPanel(FMSurface);
    panel.layer.cornerRadius = 8;
    panel.layer.borderWidth = 1;
    panel.layer.borderColor = FMBorder.CGColor;

    _permissions = FMPermissions();
    _dots = [NSMutableArray array];
    _buttons = [NSMutableArray array];
    _allowed = [NSMutableArray array];
    _details = [NSMutableArray array];
    // Each row hangs from the one above it, with a line between.
    NSTextField *above = nil;
    for (NSUInteger i = 0; i < _permissions.count; i++) {
        FMPermission *permission = _permissions[i];
        NSView *dot = FMPanel(FMIdle);
        dot.layer.cornerRadius = 4;
        NSTextField *name = FMLabel(permission.name, 15, @"Medium", FMText);
        NSTextField *tag = FMLabel(permission.required ? @"Required" : @"Optional", 11, @"Medium", permission.required ? FMHoney : FMDim);
        NSTextField *detail = FMLabel(permission.detail, 12, @"Regular", FMDim);
        detail.lineBreakMode = NSLineBreakByWordWrapping;
        detail.maximumNumberOfLines = 0;
        detail.preferredMaxLayoutWidth = 300;
        [detail setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];
        FMButton *button = [[FMButton alloc] initWithTitle:@"Allow" style:FMButtonQuiet target:self action:@selector(allow:)];
        button.compact = YES;
        button.tag = (NSInteger)i;
        NSTextField *allowed = FMLabel(@"Allowed", 13, @"Medium", FMLive);
        [_dots addObject:dot];
        [_buttons addObject:button];
        [_allowed addObject:allowed];
        [_details addObject:detail];

        for (NSView *view in @[dot, name, tag, detail, button, allowed]) [panel addSubview:view];
        NSView *line = FMPanel(FMBorder);
        if (above) [panel addSubview:line];
        [NSLayoutConstraint activateConstraints:@[
            [dot.leadingAnchor constraintEqualToAnchor:panel.leadingAnchor constant:18],
            [dot.widthAnchor constraintEqualToConstant:8],
            [dot.heightAnchor constraintEqualToConstant:8],
            [dot.centerYAnchor constraintEqualToAnchor:name.centerYAnchor],
            [name.leadingAnchor constraintEqualToAnchor:dot.trailingAnchor constant:12],
            [name.topAnchor constraintEqualToAnchor:above ? line.bottomAnchor : panel.topAnchor constant:14],
            [tag.leadingAnchor constraintEqualToAnchor:name.trailingAnchor constant:8],
            [tag.firstBaselineAnchor constraintEqualToAnchor:name.firstBaselineAnchor],
            [detail.leadingAnchor constraintEqualToAnchor:name.leadingAnchor],
            [detail.topAnchor constraintEqualToAnchor:name.bottomAnchor constant:2],
            [detail.trailingAnchor constraintEqualToAnchor:button.leadingAnchor constant:-20],
            [button.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor constant:-16],
            [button.widthAnchor constraintEqualToConstant:84],
            [button.centerYAnchor constraintEqualToAnchor:name.centerYAnchor constant:8],
            [allowed.trailingAnchor constraintEqualToAnchor:button.trailingAnchor constant:-6],
            [allowed.centerYAnchor constraintEqualToAnchor:button.centerYAnchor],
        ]];
        if (above) {
            [NSLayoutConstraint activateConstraints:@[
                [line.topAnchor constraintEqualToAnchor:above.bottomAnchor constant:14],
                [line.leadingAnchor constraintEqualToAnchor:panel.leadingAnchor],
                [line.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
                [line.heightAnchor constraintEqualToConstant:1],
            ]];
        }
        above = detail;
    }
    if (above) [panel.bottomAnchor constraintEqualToAnchor:above.bottomAnchor constant:14].active = YES;

    _scanHeader = FMLabel(@"Your macros", 12, @"Medium", FMDim);
    _scanBar = [FMProgressBar new];
    _scanMessage = FMLabel(@"", 13, @"Regular", FMText);
    [_scanMessage setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];
    _doneButton = [[FMButton alloc] initWithTitle:@"Done" style:FMButtonPrimary target:self action:@selector(finish:)];
    _scanHeader.hidden = _scanBar.hidden = _scanMessage.hidden = YES;

    for (NSView *view in @[title, _intro, panel, _scanHeader, _scanBar, _scanMessage, _doneButton]) [self addSubview:view];
    [NSLayoutConstraint activateConstraints:@[
        [title.topAnchor constraintEqualToAnchor:self.topAnchor constant:62],
        [title.leadingAnchor constraintEqualToAnchor:self.leadingAnchor constant:44],
        [_intro.topAnchor constraintEqualToAnchor:title.bottomAnchor constant:2],
        [_intro.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_intro.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [panel.topAnchor constraintEqualToAnchor:_intro.bottomAnchor constant:24],
        [panel.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [panel.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [_scanHeader.topAnchor constraintEqualToAnchor:panel.bottomAnchor constant:26],
        [_scanHeader.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_scanBar.topAnchor constraintEqualToAnchor:_scanHeader.bottomAnchor constant:10],
        [_scanBar.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_scanBar.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
        [_scanMessage.topAnchor constraintEqualToAnchor:_scanBar.bottomAnchor constant:10],
        [_scanMessage.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_scanMessage.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
        [_doneButton.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
        [_doneButton.bottomAnchor constraintEqualToAnchor:self.bottomAnchor constant:-28],
        [_doneButton.widthAnchor constraintEqualToConstant:160],
    ]];
}

// Text wraps to the width it has, which is only known once the view is laid out.
- (void)layout {
    [super layout];
    BOOL changed = NO;
    for (NSTextField *label in [_details arrayByAddingObject:_intro]) {
        CGFloat width = label.frame.size.width;
        if (width > 0 && label.preferredMaxLayoutWidth != width) {
            label.preferredMaxLayoutWidth = width;
            changed = YES;
        }
    }
    if (changed) [super layout];
}

- (BOOL)ready {
    for (FMPermission *permission in _permissions) {
        if (permission.required && !permission.granted) return NO;
    }
    return YES;
}

- (void)refreshPermissions {
    for (NSUInteger i = 0; i < _permissions.count; i++) {
        FMPermission *permission = _permissions[i];
        BOOL granted = permission.granted;
        _dots[i].layer.backgroundColor = (granted ? FMLive : permission.required ? FMHoney : FMIdle).CGColor;
        _buttons[i].hidden = granted;
        _allowed[i].hidden = !granted;
    }
    _intro.stringValue = self.ready ? @"Everything Fuzzy Macro needs is allowed."
                                    : @"Fuzzy Macro needs these from macOS. Allow each one marked Required, then come back here.";
}

- (void)allow:(FMButton *)button {
    [_permissions[button.tag] request];
}

- (void)finish:(id)sender {
    if (self.done) self.done();
}

- (void)scanProgress:(double)fraction message:(NSString *)message {
    _scanHeader.hidden = _scanBar.hidden = _scanMessage.hidden = NO;
    _scanBar.indeterminate = NO;
    _scanBar.doubleValue = fraction * 100;
    _scanMessage.stringValue = message;
    _doneButton.enabled = NO;
}

- (void)scanFinished:(NSString *)message {
    _scanBar.doubleValue = 100;
    _scanMessage.stringValue = message;
    _doneButton.enabled = YES;
}

@end
