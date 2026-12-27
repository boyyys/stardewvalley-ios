// Touch controls: pixel-style sticks and buttons over the game, in the colours of its panels, shown
// only while playing.
// They drive an SDL virtual game controller, so Terraria handles them with its own complete
// controller support; the buttons below are its default controller layout. Everywhere else on the
// screen, and in every menu, a touch is a mouse click as SDL delivers it.
//
// TerrariaHost calls app_frame once per frame, on the main thread.
#import <UIKit/UIKit.h>
#include "controls_art.h"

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

// ---- the look: Terraria's blue panels as discs of square pixels, with icons drawn for this app ---------
static UIImage *picture(int w, int h, UIColor *(^colour)(int x, int y)) {
    UIGraphicsImageRendererFormat *format = [UIGraphicsImageRendererFormat preferredFormat];
    format.scale = 1;
    return [[[UIGraphicsImageRenderer alloc] initWithSize:CGSizeMake(w, h) format:format] imageWithActions:^(UIGraphicsImageRendererContext *c) {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) {
                UIColor *k = colour(x, y);
                if (!k)
                    continue;
                [k setFill];
                UIRectFill(CGRectMake(x, y, 1, 1));
            }
    }];
}

static UIColor *rgb(unsigned c, CGFloat alpha) {
    return [UIColor colorWithRed:(c >> 16) / 255.0 green:(c >> 8 & 255) / 255.0 blue:(c & 255) / 255.0 alpha:alpha];
}

static UIImageView *pixels(UIImage *image, CGFloat width, CGFloat height) {
    UIImageView *v = [[UIImageView alloc] initWithImage:image];
    v.frame = CGRectMake(0, 0, width, height);
    v.layer.magnificationFilter = kCAFilterNearest;
    return v;
}

static UIImageView *disc_view(CGFloat d, unsigned fill, CGFloat alpha) {
    int n = (int)(d / 2);      // two points per pixel
    CGFloat r = n / 2.0;
    return pixels(picture(n, n, ^UIColor *(int x, int y) {
        CGFloat q = hypot(x + 0.5 - r, y + 0.5 - r);
        return q > r ? nil : q > r - 1.3 ? rgb(0x14183A, 0.85) : q > r - 2.5 ? rgb(0x8296E6, 0.6) : rgb(fill, alpha);
    }), d, d);
}

static UIImageView *icon_view(const char *const *rows, CGFloat pixel) {
    return pixels(picture(14, 14, ^UIColor *(int x, int y) {
        return rows[y][x] == ' ' ? nil : rgb(icon_colour(rows[y][x]), 1);
    }), 14 * pixel, 14 * pixel);
}

// Done by the .NET side (Host/GameActions.cs): the game has no controller button for these. It has one
// for the inventory, but that does other things while the pointer is on an item.
enum { DO_HIT = -1, DO_HEAL = 1, DO_MANA = 2, DO_BUFF = 4, DO_ZOOM_IN = 8, DO_ZOOM_OUT = 16, DO_BAG = 32, DO_KEYBOARD = 64 };
#define ACTION 200   // one of these instead of a button: ACTION + DO_...
static int g_pressed, g_held;
static float g_pinch = 1;

// ---- aiming and hitting ----------------------------------------------------------------------------
// The right stick aims and hits. The hit button only hits: in the direction the player walks, or at
// the target while the game's lock-on is active, which then does the aiming, or at the cross while
// that is moved by hand (smart cursor off). With the cross and a tool or a block in hand, a gentle push
// of the stick only moves the cross, to pick the block; all the way also digs or places.
static BOOL g_stick, g_hit, g_locked, g_manual, g_blocks;
static CGFloat g_aim_x, g_aim_y, g_facing = 1;
static BOOL stick_hits(void) { return g_stick && (!g_manual || !g_blocks || hypot(g_aim_x, g_aim_y) > 0.75); }
static void aim(void) {
    BOOL ahead = g_hit && !g_stick && !g_locked && !g_manual;
    set_axis(AXIS_RIGHT_X, g_stick ? g_aim_x : ahead ? g_facing * 0.7 : 0);
    set_axis(AXIS_RIGHT_Y, g_stick ? g_aim_y : 0);
    set_axis(AXIS_RIGHT_TRIGGER, stick_hits() || g_hit ? 1 : -1);
}
// 1: the right stick hits, 2: the hit button does. Host/GameActions.cs keeps every weapon swinging.
int app_hitting(void) { return (stick_hits() ? 1 : 0) | (g_hit ? 2 : 0); }

// The practice player's thumb on the right stick (terraria-scout/client/AutoPlay.cs).
void app_test_stick(float x, float y, int held) { g_stick = held; g_aim_x = x; g_aim_y = y; aim(); }

// ---- a finger that rests is a right click ----------------------------------------------------------
// In the inventory only: opens bags, splits stacks, puts equipment on. So there a tap has to click
// when the finger leaves, not when it lands. FNA asks here for the mouse (pinvoke_override in main.m).
extern unsigned SDL_GetMouseState(int *x, int *y);
static BOOL g_rest_is_right;
static int g_test_x, g_test_y, g_test = -1;      // the practice player's finger: 1 down, 0 up
void app_test_touch(int x, int y, int down) { g_test_x = x; g_test_y = y; g_test = down; }

unsigned app_mouse(int *x, int *y) {
    static BOOL was, right;
    static CFTimeInterval since;
    static int fromX, fromY, clicks;
    unsigned raw = SDL_GetMouseState(x, y);
    if (g_test >= 0) { *x = g_test_x; *y = g_test_y; raw = g_test; }
    if (!g_rest_is_right && !clicks && !right) {
        was = NO;                                // a finger already down when the bag opens is no tap
        if (raw & 1) { was = YES; since = -1; }
        return raw;
    }
    BOOL down = raw & 1;
    CFTimeInterval now = CACurrentMediaTime();
    if (down && !was) { since = now; fromX = *x; fromY = *y; }
    if (hypot(*x - fromX, *y - fromY) > 14 && !right)
        since = -1;                              // slid away: neither
    if (down && !right && since > 0 && now - since > 0.35) {
        right = YES;
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    }
    if (!down) {
        if (was && !right && since > 0)
            clicks = 4;                          // for this many looks at the mouse
        right = NO;
    }
    was = down;
    raw &= ~5u;
    if (right) raw |= 4;
    if (clicks) { clicks--; raw |= 1; }
    return raw;
}

// ---- a button ------------------------------------------------------------------------------------
@interface PadButton : UIView
@property (nonatomic) BOOL closes;
@property (nonatomic) BOOL lit;
@end

@implementation PadButton {
    int _button;
    UIView *_face;
    UIImageView *_icon, *_close, *_glow;
}
- (instancetype)initWithIcon:(const char *const *)icon button:(int)button diameter:(CGFloat)d pixel:(CGFloat)pixel {
    self = [super initWithFrame:CGRectMake(0, 0, d, d)];
    _button = button;
    _face = [[UIView alloc] initWithFrame:self.bounds];
    _face.userInteractionEnabled = NO;
    [_face addSubview:disc_view(d, 0x3F5297, 0.6)];
    _glow = disc_view(d, 0xE0A030, 0.75);
    _glow.hidden = YES;
    [_face addSubview:_glow];
    _icon = icon_view(icon, pixel);
    _close = icon_view(ICON_CLOSE, pixel);
    for (UIView *v in @[_icon, _close]) {
        v.center = CGPointMake(d / 2, d / 2);
        [_face addSubview:v];
    }
    _face.alpha = 0.85;
    [self addSubview:_face];
    self.closes = NO;
    return self;
}
// Shows its second icon: a cross to close while its window is open, or the one given here.
- (void)second:(const char *const *)icon pixel:(CGFloat)pixel { _close.image = icon_view(icon, pixel).image; }
- (void)setCloses:(BOOL)closes { _icon.hidden = closes; _close.hidden = !closes; }
- (BOOL)lit { return !_glow.hidden; }
- (void)setLit:(BOOL)lit { _glow.hidden = !lit; }
- (void)press:(BOOL)down {
    _face.alpha = down ? 1 : 0.85;
    _face.transform = down ? CGAffineTransformMakeScale(0.9, 0.9) : CGAffineTransformIdentity;
    if (_button == DO_HIT) {
        g_hit = down;
        aim();
    } else if (_button < ACTION)
        set_button(_button, down);
    else if (down) {
        g_pressed |= _button - ACTION;
        g_held |= _button - ACTION;
    } else
        g_held &= ~(_button - ACTION);
}
// A little larger to the finger than to the eye.
- (BOOL)pointInside:(CGPoint)p withEvent:(UIEvent *)e { return CGRectContainsPoint(CGRectInset(self.bounds, -4, -4), p); }
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e { [self press:YES]; }
- (void)touchesEnded:(NSSet *)t withEvent:(UIEvent *)e { [self press:NO]; }
- (void)touchesCancelled:(NSSet *)t withEvent:(UIEvent *)e { [self press:NO]; }
@end

// ---- a stick; the right one also hits for as long as it is touched ---------------------
@interface PadStick : UIView
@end

@implementation PadStick {
    int _axis;
    UIImageView *_knob;
}
- (instancetype)initWithAxis:(int)axis diameter:(CGFloat)d {
    self = [super initWithFrame:CGRectMake(0, 0, d, d)];
    _axis = axis;
    [self addSubview:disc_view(d, 0x3F5297, 0.38)];
    _knob = disc_view(d * 0.44, 0x788CE1, 0.85);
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
    if (_axis == AXIS_RIGHT_X) {
        g_stick = YES; g_aim_x = x; g_aim_y = y;
    } else {
        set_axis(_axis, x);
        set_axis(_axis + 1, y);
    }
    if (fabs(x) > 0.25) g_facing = x > 0 ? 1 : -1;
    aim();
}
- (void)letGo {
    CGFloat r = self.bounds.size.width / 2;
    _knob.center = CGPointMake(r, r);
    if (_axis == AXIS_RIGHT_X)
        g_stick = NO;
    else {
        set_axis(_axis, 0);
        set_axis(_axis + 1, 0);
    }
    aim();
}
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e { [self move:t.anyObject]; }
- (void)touchesMoved:(NSSet *)t withEvent:(UIEvent *)e { [self move:t.anyObject]; }
- (void)touchesEnded:(NSSet *)t withEvent:(UIEvent *)e { [self letGo]; }
- (void)touchesCancelled:(NSSet *)t withEvent:(UIEvent *)e { [self letGo]; }
@end

// ---- everything together --------------------------------------------------------------------------------

// How far the game's own hotbar, hearts and minimap move in from the sides, in points: past the
// rounded corners and the island. They are 12 points from the edge by themselves.
CGFloat app_inset(void) {
    static CGFloat test = -1;
    if (test < 0) test = getenv("APP_TEST_INSET") ? atof(getenv("APP_TEST_INSET")) : 0;
    CGFloat side = test;
    for (UIWindow *w in UIApplication.sharedApplication.windows)
        side = MAX(side, MAX(w.safeAreaInsets.left, w.safeAreaInsets.right));
    return side > 30 ? side - 14 : 0;
}

@interface ControlsView : UIView <UIGestureRecognizerDelegate>
@property (nonatomic) int state;   // see app_frame
@property (nonatomic) BOOL typing; // see app_typing
- (void)setLocked:(BOOL)locked;
- (void)setManual:(BOOL)manual;
@end

extern int app_jit_on(void);        // jit.m
extern NSString *app_jit_why(void);

@implementation ControlsView {
    NSArray<UIView *> *_playing, *_onMap;
    UILabel *_engine;
    PadStick *_move, *_aim;
    PadButton *_jump, *_bag, *_map, *_hook, *_mount, *_previous, *_next, *_smart, *_heal, *_mana, *_buff, *_zoomIn, *_zoomOut, *_keyboard, *_hit, *_lock;
}
- (instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    self.multipleTouchEnabled = YES;
    self.autoresizingMask = UIViewAutoresizingFlexibleWidth | UIViewAutoresizingFlexibleHeight;
    _move = [[PadStick alloc] initWithAxis:AXIS_LEFT_X diameter:148];
    _aim = [[PadStick alloc] initWithAxis:AXIS_RIGHT_X diameter:148];
    _jump = [[PadButton alloc] initWithIcon:ICON_JUMP button:TRIGGER + AXIS_LEFT_TRIGGER diameter:76 pixel:3];
    _hook = [[PadButton alloc] initWithIcon:ICON_HOOK button:PAD_B diameter:58 pixel:2.25];
    _mount = [[PadButton alloc] initWithIcon:ICON_RIDE button:PAD_A diameter:48 pixel:2];
    _smart = [[PadButton alloc] initWithIcon:ICON_SMART button:PAD_LEFT_STICK diameter:48 pixel:2];
    [_smart second:ICON_BY_HAND pixel:2];
    _hit = [[PadButton alloc] initWithIcon:ICON_HIT button:DO_HIT diameter:66 pixel:2.6];
    _lock = [[PadButton alloc] initWithIcon:ICON_LOCK button:PAD_X diameter:48 pixel:2];
    _bag = [[PadButton alloc] initWithIcon:ICON_BAG button:ACTION + DO_BAG diameter:46 pixel:2];
    _map = [[PadButton alloc] initWithIcon:ICON_MAP button:PAD_START diameter:46 pixel:2];
    _previous = [[PadButton alloc] initWithIcon:ICON_PREVIOUS button:PAD_LB diameter:46 pixel:1.8];
    _next = [[PadButton alloc] initWithIcon:ICON_NEXT button:PAD_RB diameter:46 pixel:1.8];
    _heal = [[PadButton alloc] initWithIcon:ICON_HEAL button:ACTION + DO_HEAL diameter:44 pixel:1.8];
    _mana = [[PadButton alloc] initWithIcon:ICON_MANA button:ACTION + DO_MANA diameter:44 pixel:1.8];
    _buff = [[PadButton alloc] initWithIcon:ICON_BUFF button:ACTION + DO_BUFF diameter:44 pixel:1.8];
    _zoomIn = [[PadButton alloc] initWithIcon:ICON_PLUS button:ACTION + DO_ZOOM_IN diameter:52 pixel:2.2];
    _zoomOut = [[PadButton alloc] initWithIcon:ICON_MINUS button:ACTION + DO_ZOOM_OUT diameter:52 pixel:2.2];
    _keyboard = [[PadButton alloc] initWithIcon:ICON_KEYBOARD button:ACTION + DO_KEYBOARD diameter:52 pixel:2.2];
    _keyboard.hidden = YES;
    [self addSubview:_keyboard];
    _playing = @[_move, _aim, _jump, _hook, _mount, _smart, _previous, _next, _heal, _mana, _buff, _hit, _lock];
    _onMap = @[_zoomIn, _zoomOut];
    for (UIView *v in [[_playing arrayByAddingObjectsFromArray:_onMap] arrayByAddingObjectsFromArray:@[_bag, _map]])
        [self addSubview:v];
    // In the menus: which mode is running.
    _engine = [[UILabel alloc] initWithFrame:CGRectZero];
    _engine.userInteractionEnabled = NO;
    _engine.numberOfLines = 0;
    NSString *off = app_jit_why().length ? [@"\n" stringByAppendingString:app_jit_why()] : @"";
    NSMutableAttributedString *text = [[NSMutableAttributedString alloc]
        initWithString:app_jit_on() ? @"\u25CF Engine: JIT" : [@"\u25CF Engine: normal, JIT off" stringByAppendingString:off]
        attributes:@{ NSFontAttributeName: [UIFont monospacedSystemFontOfSize:13 weight:UIFontWeightBold], NSForegroundColorAttributeName: UIColor.whiteColor }];
    [text addAttribute:NSForegroundColorAttributeName value:app_jit_on() ? UIColor.systemGreenColor : UIColor.systemOrangeColor range:NSMakeRange(0, 1)];
    if (off.length)
        [text addAttribute:NSFontAttributeName value:[UIFont systemFontOfSize:11] range:NSMakeRange(text.length - off.length, off.length)];
    _engine.attributedText = text;
    _engine.layer.shadowOpacity = 1;
    _engine.layer.shadowRadius = 1.5;
    _engine.layer.shadowOffset = CGSizeZero;
    [_engine sizeToFit];
    [self addSubview:_engine];
    _state = -1;
    self.state = 0;
    return self;
}
- (void)safeAreaInsetsDidChange { [self setNeedsLayout]; }
- (void)layoutSubviews {
    CGFloat w = self.bounds.size.width, h = self.bounds.size.height, inset = app_inset();
    CGFloat side = inset > 0 ? inset + 14 : 12, l = side, r = w - side;
    CGFloat pt = h / 720;                       // one of the game's 720 lines
    _move.center = CGPointMake(l + 74, h - 86);
    _aim.center = CGPointMake(r - 74, h - 86);
    _jump.center = CGPointMake(r - 190, h - 56);
    _hook.center = CGPointMake(r - 186, h - 134);
    _hit.center = CGPointMake(r - 266, h - 78);
    _mount.center = CGPointMake(r - 134, h - 178);
    _smart.center = CGPointMake(r - 80, h - 194);
    _lock.center = CGPointMake(r - 24, h - 190);
    _heal.center = CGPointMake(l + 24, h - 180);
    _mana.center = CGPointMake(l + 76, h - 194);
    _buff.center = CGPointMake(l + 128, h - 182);
    _previous.center = CGPointMake(l + 186, h - 32);
    _next.center = CGPointMake(l + 240, h - 32);
    _zoomIn.center = CGPointMake(r - 24, h - 120);
    _zoomOut.center = CGPointMake(r - 24, h - 56);
    // Right of the hotbar (the inventory is wider), and left of the minimap.
    _bag.center = CGPointMake(inset + (_state == 2 ? 600 : 463) * pt + 34, 34);
    _keyboard.center = CGPointMake(r - 26, 40);
    _map.center = CGPointMake(w - inset - 292 * pt - 32, 90 * pt + 24);
    _engine.frame = CGRectMake(MAX(l, 20), 14, _engine.bounds.size.width, _engine.bounds.size.height);
}
- (void)setState:(int)state {
    if (_state == state)
        return;
    _state = state;
    [self show:_playing when:state == 1];
    [self show:_onMap when:state == 3];
    [self show:@[_bag] when:state == 1 || state == 2];
    [self show:@[_map] when:state == 1 || state == 3];
    _bag.closes = state == 2;
    _map.closes = state == 3;
    _engine.hidden = state != 0;
    [self setNeedsLayout];
}
- (void)setLocked:(BOOL)locked { _lock.lit = locked; }
- (void)setManual:(BOOL)manual { _smart.closes = manual; }
- (void)setTyping:(BOOL)typing {
    if (_typing != typing)
        [self show:@[_keyboard] when:typing];
    _typing = typing;
}
- (void)show:(NSArray<UIView *> *)views when:(BOOL)visible {
    for (UIView *v in views) {
        if (!visible && !v.hidden)
            [v touchesCancelled:[NSSet set] withEvent:nil];   // lets go of whatever was held
        v.hidden = !visible;
    }
}
// Two fingers on the game itself: zoom, on the map and in the world.
- (void)pinched:(UIPinchGestureRecognizer *)g {
    if (_state == 1 || _state == 3)
        g_pinch *= g.scale;
    g.scale = 1;
}
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)g shouldReceiveTouch:(UITouch *)touch { return ![touch.view isDescendantOfView:self]; }
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)g shouldRecognizeSimultaneouslyWithGestureRecognizer:(UIGestureRecognizer *)o { return YES; }
// Anything that isn't a control goes to the game.
- (UIView *)hitTest:(CGPoint)point withEvent:(UIEvent *)event {
    UIView *hit = [super hitTest:point withEvent:event];
    return hit == self ? nil : hit;
}
@end

// The actions since the last call, and those still held down; and how far two fingers zoomed.
int app_actions(float *pinch) {
    int all = g_pressed | (g_held & (DO_ZOOM_IN | DO_ZOOM_OUT));
    g_pressed = 0;
    *pinch = g_pinch;
    g_pinch = 1;
    return all;
}

// The same margin as app_inset, in lines of a picture this high.
int app_inset_lines(int height) {
    CGSize s = UIScreen.mainScreen.bounds.size;
    return (int)(app_inset() * height / MIN(s.width, s.height) + 0.5);
}

// playing: 0 menus, 1 in the world, 2 the inventory or another window is open, 3 the full map is open
// flags: 1 the inventory is open, 2 the game's lock-on is active, 4 the cross is moved by hand (no smart
// cursor), 8 a tool or a block is in hand
static ControlsView *controls;
void app_frame(int playing, int flags) {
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
        UIPinchGestureRecognizer *pinch = [[UIPinchGestureRecognizer alloc] initWithTarget:controls action:@selector(pinched:)];
        pinch.cancelsTouchesInView = NO;
        pinch.delegate = controls;
        [game addGestureRecognizer:pinch];
    }
    controls.state = g_pad ? playing : 0;
    g_rest_is_right = playing == 2 && (flags & 1);
    BOOL locked = (flags & 2) != 0, manual = (flags & 4) != 0, blocks = (flags & 8) != 0;
    if (g_locked != locked || g_manual != manual || g_blocks != blocks) {
        g_locked = locked; g_manual = manual; g_blocks = blocks;
        [controls setLocked:locked];
        [controls setManual:manual];
        aim();
    }
}

// Whether the game takes text now: shows the button that brings up the keyboard and puts it away.
void app_typing(int now) { controls.typing = now != 0; }
