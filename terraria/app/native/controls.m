// Touch controls: grey pixel-style sticks and buttons over the game, shown only while playing.
// They drive an SDL virtual game controller, so Terraria handles them with its own complete
// controller support; the buttons below are its default controller layout. Everywhere else on the
// screen, and in every menu, a touch is a mouse click as SDL delivers it.
//
// TerrariaHost calls app_frame once per frame, on the main thread.
#import <UIKit/UIKit.h>

extern int SDL_JoystickAttachVirtual(int type, int axes, int buttons, int hats);
extern void *SDL_JoystickOpen(int index);
extern int SDL_JoystickSetVirtualAxis(void *joystick, int axis, short value);
extern int SDL_JoystickSetVirtualButton(void *joystick, int button, unsigned char value);

enum { AXIS_LEFT_X, AXIS_LEFT_Y, AXIS_RIGHT_X, AXIS_RIGHT_Y, AXIS_LEFT_TRIGGER, AXIS_RIGHT_TRIGGER };
enum { PAD_A, PAD_B, PAD_X, PAD_Y, PAD_BACK, PAD_GUIDE, PAD_START, PAD_LEFT_STICK, PAD_RIGHT_STICK, PAD_LB, PAD_RB };
#define TRIGGER 100   // a trigger instead of a button: TRIGGER + axis

static void *g_pad;

// Terraria only listens to the first controller it finds, so a real one (or the one the simulator
// makes up) would switch the touch buttons off. FNA reads controllers through these two instead of
// SDL's (see pinvoke_override in main.m): every controller also reports what the touch buttons do.
extern int SDL_JoystickInstanceID(void *joystick);
extern void *SDL_GameControllerFromInstanceID(int instance);
extern short SDL_GameControllerGetAxis(void *controller, int axis);
extern unsigned char SDL_GameControllerGetButton(void *controller, int button);

static void *touch_controller(void *asked) {
    void *touch = g_pad ? SDL_GameControllerFromInstanceID(SDL_JoystickInstanceID(g_pad)) : NULL;
    return touch == asked ? NULL : touch;
}

short app_pad_axis(void *controller, int axis) {
    void *touch = touch_controller(controller);
    int a = SDL_GameControllerGetAxis(controller, axis), b = touch ? SDL_GameControllerGetAxis(touch, axis) : 0;
    return (short)(abs(b) > abs(a) ? b : a);
}

unsigned char app_pad_button(void *controller, int button) {
    void *touch = touch_controller(controller);
    return SDL_GameControllerGetButton(controller, button) || (touch && SDL_GameControllerGetButton(touch, button));
}

static void set_axis(int axis, CGFloat value) {
    SDL_JoystickSetVirtualAxis(g_pad, axis, (short)(MAX(-1, MIN(1, value)) * 32767));
}

static void set_button(int button, BOOL down) {
    if (button >= TRIGGER)
        set_axis(button - TRIGGER, down ? 1 : -1);
    else
        SDL_JoystickSetVirtualButton(g_pad, button, down);
}

// A disc of big square pixels with a lighter upper and darker lower edge.
static UIImage *pixel_disc(int size, CGFloat light, CGFloat alpha) {
    UIGraphicsImageRendererFormat *format = [UIGraphicsImageRendererFormat preferredFormat];
    format.scale = 1;
    return [[[UIGraphicsImageRenderer alloc] initWithSize:CGSizeMake(size, size) format:format] imageWithActions:^(UIGraphicsImageRendererContext *c) {
        CGFloat r = size / 2.0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++) {
                CGFloat d = hypot(x + 0.5 - r, y + 0.5 - r);
                if (d > r)
                    continue;
                CGFloat w = d > r - 1.2 ? light * 0.35 : d > r - 2.4 ? light * (y < r ? 1.25 : 0.75) : light;
                [[UIColor colorWithWhite:MIN(1, w) alpha:alpha] setFill];
                [c fillRect:CGRectMake(x, y, 1, 1)];
            }
    }];
}

static UIImageView *disc_view(CGFloat diameter, CGFloat light, CGFloat alpha) {
    UIImageView *v = [[UIImageView alloc] initWithImage:pixel_disc((int)(diameter / 4), light, alpha)];
    v.frame = CGRectMake(0, 0, diameter, diameter);
    v.layer.magnificationFilter = kCAFilterNearest;
    return v;
}

// ---- a button ------------------------------------------------------------------------------------
@interface PadButton : UIView
@end

@implementation PadButton {
    int _button;
    UIImageView *_disc;
}
- (instancetype)initWithLabel:(NSString *)label button:(int)button diameter:(CGFloat)d {
    self = [super initWithFrame:CGRectMake(0, 0, d, d)];
    _button = button;
    _disc = disc_view(d, 0.55, 0.55);
    [self addSubview:_disc];
    UILabel *text = [[UILabel alloc] initWithFrame:self.bounds];
    text.text = label;
    text.textAlignment = NSTextAlignmentCenter;
    text.font = [UIFont monospacedSystemFontOfSize:label.length > 2 ? d / 5.2 : d / 2.6 weight:UIFontWeightHeavy];
    text.textColor = [UIColor colorWithWhite:1 alpha:0.9];
    [self addSubview:text];
    return self;
}
- (void)press:(BOOL)down {
    _disc.alpha = down ? 1 : 0.8;
    _disc.transform = down ? CGAffineTransformMakeScale(0.92, 0.92) : CGAffineTransformIdentity;
    set_button(_button, down);
}
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e { [self press:YES]; }
- (void)touchesEnded:(NSSet *)t withEvent:(UIEvent *)e { [self press:NO]; }
- (void)touchesCancelled:(NSSet *)t withEvent:(UIEvent *)e { [self press:NO]; }
@end

// ---- a stick; the right one also holds the "use item" trigger while it is touched ---------------------
@interface PadStick : UIView
@end

@implementation PadStick {
    int _axis, _trigger;
    UIImageView *_knob;
}
- (instancetype)initWithAxis:(int)axis trigger:(int)trigger diameter:(CGFloat)d {
    self = [super initWithFrame:CGRectMake(0, 0, d, d)];
    _axis = axis;
    _trigger = trigger;
    [self addSubview:disc_view(d, 0.35, 0.4)];
    _knob = disc_view(d * 0.45, 0.7, 0.75);
    _knob.center = CGPointMake(d / 2, d / 2);
    [self addSubview:_knob];
    return self;
}
- (void)move:(UITouch *)touch {
    CGPoint p = [touch locationInView:self];
    CGFloat r = self.bounds.size.width / 2, x = (p.x - r) / (r * 0.75), y = (p.y - r) / (r * 0.75), n = hypot(x, y);
    if (n > 1) { x /= n; y /= n; }
    _knob.center = CGPointMake(r + x * r * 0.55, r + y * r * 0.55);
    if (n < 0.2) x = y = 0;
    set_axis(_axis, x);
    set_axis(_axis + 1, y);
}
- (void)letGo {
    CGFloat r = self.bounds.size.width / 2;
    _knob.center = CGPointMake(r, r);
    set_axis(_axis, 0);
    set_axis(_axis + 1, 0);
    if (_trigger >= 0) set_axis(_trigger, -1);
}
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e { [self move:t.anyObject]; if (_trigger >= 0) set_axis(_trigger, 1); }
- (void)touchesMoved:(NSSet *)t withEvent:(UIEvent *)e { [self move:t.anyObject]; }
- (void)touchesEnded:(NSSet *)t withEvent:(UIEvent *)e { [self letGo]; }
- (void)touchesCancelled:(NSSet *)t withEvent:(UIEvent *)e { [self letGo]; }
@end

// ---- everything together --------------------------------------------------------------------------------
@interface ControlsView : UIView
@property (nonatomic) int state;   // 0 menus: nothing; 1 playing: all; 2 inventory or map open: only its button
@end

@implementation ControlsView {
    NSArray<UIView *> *_playing;
    PadStick *_move, *_aim;
    PadButton *_jump, *_bag, *_map, *_hook, *_mount, *_previous, *_next, *_smart;
}
- (instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    self.multipleTouchEnabled = YES;
    self.autoresizingMask = UIViewAutoresizingFlexibleWidth | UIViewAutoresizingFlexibleHeight;
    _move = [[PadStick alloc] initWithAxis:AXIS_LEFT_X trigger:-1 diameter:140];
    _aim = [[PadStick alloc] initWithAxis:AXIS_RIGHT_X trigger:AXIS_RIGHT_TRIGGER diameter:140];
    _jump = [[PadButton alloc] initWithLabel:@"JUMP" button:TRIGGER + AXIS_LEFT_TRIGGER diameter:76];
    _hook = [[PadButton alloc] initWithLabel:@"HOOK" button:PAD_B diameter:56];
    _mount = [[PadButton alloc] initWithLabel:@"RIDE" button:PAD_A diameter:48];
    _smart = [[PadButton alloc] initWithLabel:@"SMART" button:PAD_LEFT_STICK diameter:48];
    _bag = [[PadButton alloc] initWithLabel:@"BAG" button:PAD_Y diameter:48];
    _map = [[PadButton alloc] initWithLabel:@"MAP" button:PAD_BACK diameter:48];
    _previous = [[PadButton alloc] initWithLabel:@"<" button:PAD_LB diameter:48];
    _next = [[PadButton alloc] initWithLabel:@">" button:PAD_RB diameter:48];
    _playing = @[_move, _aim, _jump, _hook, _mount, _smart, _map, _previous, _next];
    for (UIView *v in [_playing arrayByAddingObject:_bag])
        [self addSubview:v];
    self.state = 0;
    return self;
}
- (void)layoutSubviews {
    CGFloat w = self.bounds.size.width, h = self.bounds.size.height;
    CGFloat l = MAX(self.safeAreaInsets.left, 20), r = w - MAX(self.safeAreaInsets.right, 20);
    _move.center = CGPointMake(l + 80, h - 92);
    _aim.center = CGPointMake(r - 80, h - 92);
    _jump.center = CGPointMake(r - 190, h - 60);
    _hook.center = CGPointMake(r - 178, h - 136);
    _smart.center = CGPointMake(r - 30, h - 196);
    _mount.center = CGPointMake(r - 90, h - 196);
    _previous.center = CGPointMake(l + 180, h - 34);
    _next.center = CGPointMake(l + 236, h - 34);
    _map.center = CGPointMake(l + 28, h - 196);
    _bag.center = CGPointMake(l + 88, h - 196);
}
- (void)setState:(int)state {
    if (_state == state && self.superview)
        return;
    _state = state;
    for (UIView *v in _playing) {
        v.hidden = state != 1;
        if (v.hidden) [v touchesCancelled:[NSSet set] withEvent:nil];   // lets go of whatever was held
    }
    _bag.hidden = state == 0;
}
// Anything that isn't a control goes to the game.
- (UIView *)hitTest:(CGPoint)point withEvent:(UIEvent *)event {
    UIView *hit = [super hitTest:point withEvent:event];
    return hit == self ? nil : hit;
}
@end

// playing: 0 menus, 1 in the world, 2 in the world with the inventory, map or a window open
void app_frame(int playing) {
    static ControlsView *controls;
    if (!controls) {
        UIWindow *window = nil;
        for (UIWindow *w in UIApplication.sharedApplication.windows)
            if (!w.hidden && w.rootViewController.view)
                window = w;
        if (!window)
            return;
        int index = SDL_JoystickAttachVirtual(1 /* game controller */, 6, 15, 0);
        g_pad = index >= 0 ? SDL_JoystickOpen(index) : NULL;
        printf("[app] touch controls: virtual controller %d\n", index);
        set_axis(AXIS_LEFT_TRIGGER, -1);
        set_axis(AXIS_RIGHT_TRIGGER, -1);
        UIView *game = window.rootViewController.view;
        controls = [[ControlsView alloc] initWithFrame:game.bounds];
        [game addSubview:controls];
    }
    controls.state = g_pad ? playing : 0;
}
