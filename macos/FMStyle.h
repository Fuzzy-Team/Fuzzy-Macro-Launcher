#import <Cocoa/Cocoa.h>

// The macro's own dark theme and its Poppins type, so both feel like one product.
NSColor *FMColor(uint32_t rgb, CGFloat alpha);
#define FMBackground FMColor(0x121212, 1)
#define FMSurface FMColor(0x1E1E1E, 1)
#define FMSurfaceHover FMColor(0x2C2C2C, 1)
#define FMBorder FMColor(0x333333, 1)
#define FMText FMColor(0xE0E0E0, 1)
#define FMDim FMColor(0xA0A0A0, 1)
#define FMHoney FMColor(0xAB8062, 1)
#define FMHoneyHover FMColor(0xCD9975, 1)
#define FMDanger FMColor(0xF04747, 1)
#define FMLive FMColor(0x4CAF7A, 1)
#define FMIdle FMColor(0x666666, 1)

NSFont *FMType(NSString *weight, CGFloat size);
NSTextField *FMLabel(NSString *text, CGFloat size, NSString *weight, NSColor *color);
// A view filled with one colour, for Auto Layout.
NSView *FMPanel(NSColor *color);
// A 16 by 16 line icon by name, as listed on FMButton's icon, plus sync, up and down.
NSImage *FMIconImage(NSString *name, NSColor *color);

typedef NS_ENUM(NSInteger, FMButtonStyle) { FMButtonQuiet, FMButtonPrimary, FMButtonDangerous, FMButtonNav };

// Every button in the window. Primary is the honey Launch button, which turns red while the macro runs. Nav is a
// sidebar row with its icon and title on the left, tinted honey while selected.
@interface FMButton : NSButton
@property (nonatomic) FMButtonStyle style;
@property (nonatomic) BOOL running;
@property (nonatomic) BOOL selected;
// A smaller button that sizes itself to its title, like Update and Change Version.
@property (nonatomic) BOOL compact;
// A line icon in place of the title: new, profiles, settings, more, copy, save, bug, trash or check. Set a toolTip
// so it says what it does. A Nav button shows it beside its title.
@property (nonatomic, copy) NSString *icon;
- (instancetype)initWithTitle:(NSString *)title style:(FMButtonStyle)style target:(id)target action:(SEL)action;
@end

// A thin bar in the macro's honey colour. Indeterminate shows a segment sliding across.
@interface FMProgressBar : NSView
@property (nonatomic) double doubleValue;
@property (nonatomic) BOOL indeterminate;
- (void)startAnimation:(id)sender;
- (void)stopAnimation:(id)sender;
@end
