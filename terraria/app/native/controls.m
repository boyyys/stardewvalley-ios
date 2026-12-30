// Touch controls: pixel-style sticks and buttons over the game, in the colours of its panels, shown
// only while playing.
// They drive an SDL virtual game controller, so Terraria handles them with its own complete
// controller support; the buttons below are its default controller layout. Everywhere else on the
// screen, and in every menu, a touch is a mouse click as SDL delivers it.
//
// TerrariaHost calls app_frame every few frames, on the main thread.
#import "controls.h"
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

UIColor *rgb(unsigned c, CGFloat alpha) {
    return [UIColor colorWithRed:(c >> 16) / 255.0 green:(c >> 8 & 255) / 255.0 blue:(c & 255) / 255.0 alpha:alpha];
}

static UIImageView *pixels(UIImage *image, CGFloat width, CGFloat height) {
    UIImageView *v = [[UIImageView alloc] initWithImage:image];
    v.frame = CGRectMake(0, 0, width, height);
    v.layer.magnificationFilter = kCAFilterNearest;
    return v;
}

// The same colour lighter or darker, for a disc's rim and a stick's knob.
static UIColor *shade(unsigned c, CGFloat strength, CGFloat light, CGFloat most, CGFloat alpha) {
    CGFloat h, s, b, a;
    [rgb(c, 1) getHue:&h saturation:&s brightness:&b alpha:&a];
    return [UIColor colorWithHue:h saturation:MIN(1, s * strength) brightness:MIN(most, b * light) alpha:alpha];
}
static UIImage *disc(CGFloat d, UIColor *fill, UIColor *rim, UIColor *edge) {
    int n = (int)(d / 2);      // two points per pixel
    CGFloat r = n / 2.0;
    return picture(n, n, ^UIColor *(int x, int y) {
        CGFloat q = hypot(x + 0.5 - r, y + 0.5 - r);
        return q > r ? nil : q > r - 1.3 ? edge : q > r - 2.5 ? rim : fill;
    });
}
static UIImage *painted(CGFloat d, unsigned c, CGFloat alpha) {
    return disc(d, rgb(c, alpha), shade(c, 0.75, 1.5, 1, 0.6), shade(c, 1.1, 0.4, 0.23, 0.85));
}
static UIImageView *disc_view(CGFloat d, unsigned c, CGFloat alpha) { return pixels(painted(d, c, alpha), d, d); }

static UIImageView *icon_view(const char *const *rows, CGFloat pixel) {
    return pixels(picture(ICON, ICON, ^UIColor *(int x, int y) {
        return rows[y][x] == ' ' ? nil : rgb(icon_colour(rows[y][x]), 1);
    }), ICON * pixel, ICON * pixel);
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

// ---- walking and jumping ---------------------------------------------------------------------------
// Pushing the left stick up jumps, for as long as it stays up, standing or walking; the jump button does
// too. Not where the game has another use for up: climbing a rope, turning gravity round. After that it
// takes a new push, or the player would jump off the end of every rope.
static BOOL g_jump, g_up, g_up_taken, g_up_spent;
static void jump(void) {
    if (g_up_taken) g_up_spent = g_up;
    set_axis(AXIS_LEFT_TRIGGER, g_jump || (g_up && !g_up_spent) ? 1 : -1);
}
// How far it is pushed, 0 to 1 each way. The game starts to walk at a quarter and goes up and down at
// 0.4, so what is just past the dead zone has to count for a bit more than a quarter.
static void walk(CGFloat x, CGFloat y) {
    CGFloat n = hypot(x, y), out = n <= g_look.dead ? 0 : 0.3 + 0.7 * (n - g_look.dead) / (1 - g_look.dead);
    set_axis(AXIS_LEFT_X, n > 0 ? x / n * out : 0);
    set_axis(AXIS_LEFT_Y, n > 0 ? y / n * out : 0);
    // Down again needs a little less, or it would flutter at the line.
    g_up = g_look.upJumps && n > g_look.dead && -y >= g_look.jumpAt - (g_up ? 0.08 : 0);
    if (!g_up) g_up_spent = NO;
    jump();
}
void app_test_walk(float x, float y) { walk(x, y); }     // the practice player's thumb on the left stick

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

// ---- what every control has -----------------------------------------------------------------------
PadLook g_look = { 1, 0, NO, YES, BLUE, YES, 0.2, YES, 0.55 };

@implementation PadControl
- (instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    _factor = 1;
    return self;
}
- (void)letGo {}
- (void)paint:(unsigned)colour {}
@end

// ---- a button ------------------------------------------------------------------------------------
@interface PadButton : PadControl
@property (nonatomic) BOOL closes;
@property (nonatomic) BOOL lit;
@property (nonatomic, copy) void (^tapped)(void);    // instead of a button of the game
@property (nonatomic, readonly) BOOL down;
- (void)popUp;
@end

@implementation PadButton {
    int _button;
    UIView *_face;
    UIImageView *_disc, *_icon, *_close, *_glow;
    unsigned _painted;
}
- (instancetype)initWithIcon:(const char *const *)icon button:(int)button diameter:(CGFloat)d pixel:(CGFloat)pixel {
    self = [super initWithFrame:CGRectMake(0, 0, d, d)];
    _button = button;
    _face = [[UIView alloc] initWithFrame:self.bounds];
    _face.userInteractionEnabled = NO;
    _disc = disc_view(d, BLUE, 0.6);
    _painted = BLUE;
    [_face addSubview:_disc];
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
- (void)paint:(unsigned)colour {
    if (_painted != colour)
        _disc.image = painted(self.bounds.size.width, _painted = colour, 0.6);
}
// It may be of use now.
- (void)popUp {
    _face.transform = CGAffineTransformMakeScale(0.5, 0.5);
    [UIView animateWithDuration:0.15 delay:0 options:UIViewAnimationOptionAllowUserInteraction animations:^{ self->_face.transform = CGAffineTransformIdentity; } completion:nil];
}
- (BOOL)lit { return !_glow.hidden; }
- (void)setLit:(BOOL)lit { _glow.hidden = !lit; }
- (void)press:(BOOL)down {
    _down = down;
    _face.alpha = down ? 1 : 0.85;
    _face.transform = down ? CGAffineTransformMakeScale(0.9, 0.9) : CGAffineTransformIdentity;
    if (_tapped)
        return;
    if (_button == DO_HIT) {
        g_hit = down;
        aim();
    } else if (_button == TRIGGER + AXIS_LEFT_TRIGGER) {
        g_jump = down;
        jump();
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
- (void)letGo { [self press:NO]; }
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e { [self press:YES]; }
- (void)touchesMoved:(NSSet *)t withEvent:(UIEvent *)e {}
- (void)touchesEnded:(NSSet *)t withEvent:(UIEvent *)e {
    [self press:NO];
    if (_tapped) _tapped();
}
- (void)touchesCancelled:(NSSet *)t withEvent:(UIEvent *)e { [self press:NO]; }
@end

// ---- a stick; the right one also hits for as long as it is touched ---------------------
@interface PadStick : PadControl
@property (nonatomic) BOOL drawn;
@end

@implementation PadStick {
    int _axis;
    UIImageView *_disc, *_knob;
    unsigned _painted;
    CGPoint _middle;
}
- (instancetype)initWithAxis:(int)axis diameter:(CGFloat)d {
    self = [super initWithFrame:CGRectMake(0, 0, d, d)];
    _axis = axis;
    self.isStick = YES;
    _disc = disc_view(d, BLUE, 0.38);
    [self addSubview:_disc];
    _knob = pixels(nil, d * 0.44, d * 0.44);
    [self paint:BLUE];
    _knob.center = CGPointMake(d / 2, d / 2);
    [self addSubview:_knob];
    return self;
}
- (void)paint:(unsigned)c {
    if (_painted == c && _knob.image)
        return;
    _painted = c;
    CGFloat d = self.bounds.size.width;
    _disc.image = painted(d, c, 0.38);
    _knob.image = disc(d * 0.44, shade(c, 0.8, 1.5, 0.95, 0.85), shade(c, 0.6, 1.7, 1, 0.8), shade(c, 1.1, 0.4, 0.23, 0.85));
}
// Invisible, it works all the same: only the pictures are hidden.
- (void)setDrawn:(BOOL)drawn { _disc.hidden = _knob.hidden = !drawn; }
- (BOOL)drawn { return !_disc.hidden; }
// Without seeing it, a thumb misses the middle: then the middle comes a part of the way to where the
// thumb lands, and the area is a little larger. Near its edge, landing is still a push that way.
- (BOOL)pointInside:(CGPoint)p withEvent:(UIEvent *)e {
    CGFloat more = self.drawn ? 0 : -12;
    return CGRectContainsPoint(CGRectInset(self.bounds, more, more), p);
}
- (void)land:(UITouch *)touch {
    CGPoint p = [touch locationInView:self];
    CGFloat r = self.bounds.size.width / 2, x = p.x - r, y = p.y - r, n = hypot(x, y);
    CGFloat part = self.drawn || n == 0 ? 0 : MIN(n, r * 0.35) / n;
    _middle = CGPointMake(r + x * part, r + y * part);
}
- (void)move:(UITouch *)touch {
    CGPoint p = [touch locationInView:self];
    CGFloat r = self.bounds.size.width / 2, x = (p.x - _middle.x) / (r * 0.75), y = (p.y - _middle.y) / (r * 0.75), n = hypot(x, y);
    if (n > 1) { x /= n; y /= n; }
    _knob.center = CGPointMake(r + x * r * 0.55, r + y * r * 0.55);
    if (_axis == AXIS_RIGHT_X) {
        if (n <= g_look.dead) x = y = 0;
        g_stick = YES; g_aim_x = x; g_aim_y = y;
    } else
        walk(x, y);
    if (fabs(x) > 0.25) g_facing = x > 0 ? 1 : -1;
    aim();
}
- (void)letGo {
    CGFloat r = self.bounds.size.width / 2;
    _knob.center = CGPointMake(r, r);
    if (_axis == AXIS_RIGHT_X)
        g_stick = NO;
    else
        walk(0, 0);
    aim();
}
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e { [self land:t.anyObject]; [self move:t.anyObject]; }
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

extern int app_jit_on(void);        // jit.m
extern NSString *app_jit_why(void);

@implementation ControlsView {
    NSArray<PadControl *> *_playing, *_onMap, *_all;
    UILabel *_engine, *_editText;
    UIView *_shade;
    ControlsEditor *_editor;
    PadStick *_move, *_aim;
    int _possible;                 // of the uses of the buttons
    CFTimeInterval _lastPossible[16];
    PadButton *_jump, *_bag, *_map, *_hook, *_mount, *_previous, *_next, *_smart, *_heal, *_mana, *_buff, *_zoomIn, *_zoomOut, *_keyboard, *_hit, *_lock, *_edit;
}
static id named(PadControl *c, NSString *key, NSString *name, NSString *about) {
    c.key = key; c.name = name; c.about = about;
    c.accessibilityIdentifier = key;
    return c;
}
static UILabel *shadowed(UILabel *label) {
    label.userInteractionEnabled = NO;
    label.layer.shadowOpacity = 1;
    label.layer.shadowRadius = 1.5;
    label.layer.shadowOffset = CGSizeZero;
    return label;
}
// What the buttons that come and go are for; the numbers of app_frame's flags.
enum { CAN_USE = 16, CAN_HOOK = 64, CAN_RIDE = 128, CAN_HEAL = 256, CAN_MANA = 512, CAN_BUFF = 1024, CAN_LOCK = 2048, CAN_HIT = 4096, CAN_PICK = 8192,
    CAN_ALL = CAN_USE | CAN_HOOK | CAN_RIDE | CAN_HEAL | CAN_MANA | CAN_BUFF | CAN_LOCK | CAN_HIT | CAN_PICK };
#define THIRDS(n) ((n) / 3.0)      // of a point: whole pixels on a phone
- (instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    self.multipleTouchEnabled = YES;
    self.autoresizingMask = UIViewAutoresizingFlexibleWidth | UIViewAutoresizingFlexibleHeight;
    _shade = [[UIView alloc] initWithFrame:self.bounds];
    _shade.autoresizingMask = self.autoresizingMask;
    _shade.userInteractionEnabled = NO;
    _shade.backgroundColor = [UIColor colorWithWhite:0 alpha:0.55];
    [self addSubview:_shade];
    PadButton *(^button)(const char *const *, int, CGFloat, int) = ^(const char *const *icon, int does, CGFloat d, int thirds) {
        return [[PadButton alloc] initWithIcon:icon button:does diameter:d pixel:THIRDS(thirds)];
    };
    _move = named([[PadStick alloc] initWithAxis:AXIS_LEFT_X diameter:148], @"move", @"Move", @"Walks, climbs and flies.");
    _aim = named([[PadStick alloc] initWithAxis:AXIS_RIGHT_X diameter:148], @"aim", @"Aim", @"Aims, and attacks or digs for as long as you hold it.");
    _jump = named(button(ICON_JUMP, TRIGGER + AXIS_LEFT_TRIGGER, 76, 8), @"jump", @"Jump", @"Jumps; hold it to go higher or fly.");
    _hook = named(button(ICON_HOOK, PAD_B, 58, 6), @"hook", @"Hook / use", @"Throws your hook. Next to a chest, a door or a person it turns into a hand: opens or talks.");
    [_hook second:ICON_HAND pixel:THIRDS(6)];
    _mount = named(button(ICON_RIDE, PAD_A, 48, 5), @"mount", @"Mount", @"Gets on and off your mount.");
    _smart = named(button(ICON_SMART, PAD_LEFT_STICK, 48, 5), @"cursor", @"Cursor", @"Circle: the game picks the block. Cross: you pick it with the right stick.");
    [_smart second:ICON_BY_HAND pixel:THIRDS(5)];
    _hit = named(button(ICON_HIT, DO_HIT, 66, 7), @"attack", @"Attack", @"Uses what you hold, the way you walk or at the locked enemy.");
    _lock = named(button(ICON_LOCK, PAD_X, 48, 5), @"lock", @"Lock on", @"Aims at the nearest enemy for you, until you tap it again.");
    _bag = named(button(ICON_BAG, ACTION + DO_BAG, 46, 5), @"bag", @"Bag", @"Opens and closes your inventory.");
    _bag.isNeeded = YES;                         // the way to this menu while playing
    _map = named(button(ICON_MAP, PAD_START, 46, 5), @"map", @"Map", @"Opens and closes the full map.");
    _previous = named(button(ICON_PREVIOUS, PAD_LB, 46, 5), @"previous", @"Previous", @"Takes the item before this one in your hotbar.");
    _next = named(button(ICON_NEXT, PAD_RB, 46, 5), @"next", @"Next", @"Takes the next item in your hotbar.");
    _heal = named(button(ICON_HEAL, ACTION + DO_HEAL, 44, 5), @"heal", @"Heal", @"Drinks a healing potion.");
    _mana = named(button(ICON_MANA, ACTION + DO_MANA, 44, 5), @"mana", @"Mana", @"Drinks a mana potion.");
    _buff = named(button(ICON_BUFF, ACTION + DO_BUFF, 44, 5), @"buffs", @"Buffs", @"Drinks one of every other potion you carry.");
    _zoomIn = named(button(ICON_PLUS, ACTION + DO_ZOOM_IN, 52, 6), @"zoom in", @"Zoom in", @"On the full map.");
    _zoomOut = named(button(ICON_MINUS, ACTION + DO_ZOOM_OUT, 52, 6), @"zoom out", @"Zoom out", @"On the full map.");
    _keyboard = named(button(ICON_KEYBOARD, ACTION + DO_KEYBOARD, 52, 6), @"keyboard", @"Keyboard", @"");
    _edit = named(button(ICON_PAD, 0, 46, 5), @"edit", @"Edit controls", @"");
    _hook.uses = CAN_HOOK | CAN_USE;
    _mount.uses = CAN_RIDE;
    _smart.uses = CAN_PICK;
    _hit.uses = CAN_HIT;
    _lock.uses = CAN_LOCK;
    _heal.uses = CAN_HEAL;
    _mana.uses = CAN_MANA;
    _buff.uses = CAN_BUFF;
    _possible = ~0;
    __weak ControlsView *me = self;
    _edit.tapped = ^{ me.editing = YES; };
    _playing = @[_move, _aim, _jump, _hook, _mount, _smart, _previous, _next, _heal, _mana, _buff, _hit, _lock];
    _onMap = @[_zoomIn, _zoomOut];
    _all = [[_playing arrayByAddingObjectsFromArray:_onMap] arrayByAddingObjectsFromArray:@[_bag, _map]];
    for (UIView *v in [_all arrayByAddingObjectsFromArray:@[_keyboard, _edit]])
        [self addSubview:v];
    // In the menus: which mode is running, and what the button under it is for.
    _engine = shadowed([[UILabel alloc] initWithFrame:CGRectZero]);
    _engine.numberOfLines = 0;
    NSString *off = app_jit_why().length ? [@"\n" stringByAppendingString:app_jit_why()] : @"";
    NSMutableAttributedString *text = [[NSMutableAttributedString alloc]
        initWithString:app_jit_on() ? @"\u25CF Engine: JIT" : [@"\u25CF Engine: normal, JIT off" stringByAppendingString:off]
        attributes:@{ NSFontAttributeName: [UIFont monospacedSystemFontOfSize:13 weight:UIFontWeightBold], NSForegroundColorAttributeName: UIColor.whiteColor }];
    [text addAttribute:NSForegroundColorAttributeName value:app_jit_on() ? UIColor.systemGreenColor : UIColor.systemOrangeColor range:NSMakeRange(0, 1)];
    if (off.length)
        [text addAttribute:NSFontAttributeName value:[UIFont systemFontOfSize:11] range:NSMakeRange(text.length - off.length, off.length)];
    _engine.attributedText = text;
    [_engine sizeToFit];
    [self addSubview:_engine];
    _editText = shadowed([[UILabel alloc] initWithFrame:CGRectZero]);
    _editText.text = _edit.name;
    _editText.textColor = UIColor.whiteColor;
    _editText.font = [UIFont systemFontOfSize:13 weight:UIFontWeightBold];
    [_editText sizeToFit];
    [self addSubview:_editText];
    [self load];
    [self refresh];
    return self;
}
- (void)safeAreaInsetsDidChange { [self setNeedsLayout]; }

// What the menu to change the controls shows counts as playing or as the full map.
- (int)mode { return _editor ? (_editsMap ? 3 : 1) : _state; }
- (void)refresh {
    int s = self.mode;
    [self show:_playing when:s == 1];
    [self show:_onMap when:s == 3];
    [self show:@[_bag] when:s == 1 || s == 2];
    [self show:@[_map] when:s == 1 || s == 3];
    [self show:@[_keyboard] when:_typing && !_editor];
    [self show:@[_edit] when:s == 0 || s == 2];
    _bag.closes = s == 2;
    _map.closes = s == 3;
    _engine.hidden = _editText.hidden = s != 0;
    _shade.hidden = !_editor;
    [self setNeedsLayout];
}
- (void)show:(NSArray<PadControl *> *)controls when:(BOOL)visible {
    for (PadControl *c in controls) {
        BOOL possible = !c.uses || !g_look.onlyUsable || c.always || (c.uses & _possible);
        BOOL hidden = !visible || ((c.off || !possible) && !_editor);
        if (hidden && !c.hidden)
            [c letGo];                           // of whatever was held
        c.hidden = hidden;
    }
}
- (NSArray<PadControl *> *)all { return _all; }
- (NSArray<PadControl *> *)shown {
    return [_all filteredArrayUsingPredicate:[NSPredicate predicateWithBlock:^BOOL(PadControl *c, id _) { return !c.hidden; }]];
}

- (void)layoutSubviews {
    [super layoutSubviews];
    int s = self.mode;
    CGFloat w = self.bounds.size.width, h = self.bounds.size.height, inset = app_inset();
    CGFloat side = inset > 0 ? inset + 14 : 12, l = side, r = w - side;
    CGFloat pt = h / 720;                       // one of the game's 720 lines
    _move.home = CGPointMake(l + 74, h - 86);
    _aim.home = CGPointMake(r - 74, h - 86);
    _jump.home = CGPointMake(r - 190, h - 56);
    _hook.home = CGPointMake(r - 186, h - 134);
    _hit.home = CGPointMake(r - 266, h - 78);
    _mount.home = CGPointMake(r - 134, h - 178);
    _smart.home = CGPointMake(r - 80, h - 194);
    _lock.home = CGPointMake(r - 24, h - 190);
    _heal.home = CGPointMake(l + 24, h - 180);
    _mana.home = CGPointMake(l + 76, h - 194);
    _buff.home = CGPointMake(l + 128, h - 182);
    _previous.home = CGPointMake(l + 186, h - 32);
    _next.home = CGPointMake(l + 240, h - 32);
    _zoomIn.home = CGPointMake(r - 24, h - 120);
    _zoomOut.home = CGPointMake(r - 24, h - 56);
    // Right of the hotbar (the inventory is wider), and left of the minimap: also when larger.
    CGFloat bag = 23 * _bag.factor * g_look.size, map = 23 * _map.factor * g_look.size;
    _bag.home = CGPointMake(inset + (s == 2 ? 600 : 463) * pt + 11 + bag, 11 + bag);
    _map.home = CGPointMake(w - inset - 292 * pt - 9 - map, 90 * pt + 1 + map);
    for (PadControl *c in _all) {
        CGFloat size = c.factor * g_look.size;
        c.transform = CGAffineTransformMakeScale(size, size);
        // With the inventory open its button stays next to it, or it would cover something.
        c.center = c.moved && !(c == _bag && s == 2) ? CGPointMake(c.place.x * w, c.place.y * h) : c.home;
        BOOL gone = c.off || (c.isStick && g_look.noSticks);
        [c paint:c.colour ? c.colour.unsignedIntValue : g_look.colour];
        CGFloat alpha = MAX(0.08, (1 - c.see) * (1 - g_look.see));
        c.alpha = !_editor ? alpha : gone ? 0.3 : MAX(0.3, alpha);
    }
    _move.drawn = _aim.drawn = _editor || !g_look.noSticks;
    _keyboard.center = CGPointMake(r - 26, 40);
    _engine.frame = CGRectMake(MAX(l, 20), 14, _engine.bounds.size.width, _engine.bounds.size.height);
    _edit.center = s == 2 ? CGPointMake(CGRectGetMaxX(_bag.frame) + 31, 34) : CGPointMake(MAX(l, 20) + 23, CGRectGetMaxY(_engine.frame) + 33);
    _editText.center = CGPointMake(CGRectGetMaxX(_edit.frame) + 8 + _editText.bounds.size.width / 2, _edit.center.y);
}
- (void)setState:(int)state {
    if (_state == state)
        return;
    _state = state;
    [self refresh];
}
- (void)setLocked:(BOOL)locked { _lock.lit = locked; }
- (void)setManual:(BOOL)manual { _smart.closes = manual; }
- (void)setToUse:(BOOL)toUse { _hook.closes = toUse; }
// The buttons that can't do anything right now go away, but not at once: mana and health go up and down
// all the time, and a button must not vanish under a finger.
- (void)setPossible:(int)uses {
    CFTimeInterval now = CACurrentMediaTime();
    int still = 0;
    for (int i = 0; i < 16; i++) {
        if (uses & CAN_ALL & 1 << i) _lastPossible[i] = now;
        if (_lastPossible[i] > 0 && now - _lastPossible[i] < 0.7) still |= 1 << i;
    }
    for (PadControl *c in _playing)
        if (c.uses && !c.hidden && ((PadButton *)c).down) still |= c.uses & _possible;
    if (still == _possible)
        return;
    int before = _possible;
    _possible = still;
    [self refresh];
    if (before == ~0)
        return;
    for (PadControl *c in _playing)
        if (c.uses && !c.hidden && !c.always && g_look.onlyUsable && !(c.uses & before))
            [(PadButton *)c popUp];
}
- (void)setTyping:(BOOL)typing {
    if (_typing == typing)
        return;
    _typing = typing;
    [self refresh];
}

// ---- the menu to change the controls (editor.m), and remembering what it changed ---------------------
- (BOOL)editing { return _editor != nil; }
- (void)setEditing:(BOOL)editing {
    if (editing == (_editor != nil))
        return;
    for (PadControl *c in _all)
        [c letGo];
    _editsMap = NO;
    [_editor removeFromSuperview];
    _editor = editing ? [[ControlsEditor alloc] initWithControls:self] : nil;
    if (_editor)
        [self addSubview:_editor];
    [self refresh];
}
- (void)setEditsMap:(BOOL)editsMap { _editsMap = editsMap; [self refresh]; [self layoutIfNeeded]; }

#define SAVED @"touch controls"
- (void)save {
    NSMutableDictionary *each = [NSMutableDictionary dictionary];
    for (PadControl *c in _all) {
        NSMutableDictionary *d = [NSMutableDictionary dictionaryWithDictionary:@{ @"size": @(c.factor), @"see": @(c.see), @"off": @(c.off) }];
        if (c.moved) { d[@"x"] = @(c.place.x); d[@"y"] = @(c.place.y); }
        if (c.colour) d[@"colour"] = c.colour;
        if (c.always) d[@"always"] = @YES;
        each[c.key] = d;
    }
    [NSUserDefaults.standardUserDefaults setObject:@{ @"size": @(g_look.size), @"see": @(g_look.see), @"noSticks": @(g_look.noSticks), @"grid": @(g_look.grid),
        @"colour": @(g_look.colour), @"onlyUsable": @(g_look.onlyUsable), @"dead": @(g_look.dead), @"upJumps": @(g_look.upJumps), @"jumpAt": @(g_look.jumpAt), @"each": each } forKey:SAVED];
}
static CGFloat within(NSNumber *n, CGFloat low, CGFloat high, CGFloat without) {
    return [n isKindOfClass:NSNumber.class] ? MAX(low, MIN(high, n.doubleValue)) : without;
}
- (void)load {
    NSDictionary *d = [NSUserDefaults.standardUserDefaults dictionaryForKey:SAVED];
    g_look = (PadLook){ within(d[@"size"], 0.6, 1.6, 1), within(d[@"see"], 0, 0.85, 0), within(d[@"noSticks"], 0, 1, 0) != 0, within(d[@"grid"], 0, 1, 1) != 0,
        (unsigned)within(d[@"colour"], 0, 0xFFFFFF, BLUE), within(d[@"onlyUsable"], 0, 1, 1) != 0,
        within(d[@"dead"], 0.05, 0.6, 0.2), within(d[@"upJumps"], 0, 1, 1) != 0, within(d[@"jumpAt"], 0.2, 0.95, 0.55) };
    NSDictionary *each = [d[@"each"] isKindOfClass:NSDictionary.class] ? d[@"each"] : nil;
    for (PadControl *c in _all) {
        NSDictionary *e = [each[c.key] isKindOfClass:NSDictionary.class] ? each[c.key] : nil;
        c.factor = within(e[@"size"], 0.6, 2, 1);
        c.see = within(e[@"see"], 0, 0.85, 0);
        c.off = !c.isNeeded && within(e[@"off"], 0, 1, 0) != 0;
        c.moved = e[@"x"] && e[@"y"];
        c.colour = e[@"colour"] ? @((unsigned)within(e[@"colour"], 0, 0xFFFFFF, BLUE)) : nil;
        c.always = within(e[@"always"], 0, 1, 0) != 0;
        c.place = CGPointMake(within(e[@"x"], 0, 1, 0.5), within(e[@"y"], 0, 1, 0.5));
    }
}
- (void)reset {
    [NSUserDefaults.standardUserDefaults removeObjectForKey:SAVED];
    [self load];
    [self refresh];
}
// Two fingers on the game itself: zoom, on the map and in the world.
- (void)pinched:(UIPinchGestureRecognizer *)g {
    if (_state == 1 || _state == 3)
        g_pinch *= g.scale;
    g.scale = 1;
}
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)g shouldReceiveTouch:(UITouch *)touch { return ![touch.view isDescendantOfView:self]; }
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)g shouldRecognizeSimultaneouslyWithGestureRecognizer:(UIGestureRecognizer *)o { return YES; }
// Anything that isn't a control goes to the game; while the menu is open, nothing does.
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

static ControlsView *controls;
// Whether the menu to change the controls is open: the game waits meanwhile (Host/GameActions.cs).
int app_editing(void) { return controls.editing; }
void app_test_edit(int open) { controls.editing = open != 0; }   // the practice player's

// playing: 0 menus, 1 in the world, 2 the inventory or another window is open, 3 the full map is open
// flags: 1 the inventory is open, 2 the game's lock-on is active, 4 the cross is moved by hand (no smart
// cursor), 8 a tool or a block is in hand, 16 next to something to open or somebody to talk to, 32 the
// game has its own use for up; and what is possible now: 64 a hook to throw, 128 a mount to get on or
// off, 256 to heal, 512 to refill mana, 1024 to drink other potions, 2048 an enemy to lock on, 4096
// something in hand that does anything (the names above: CAN_...)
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
    // Without a hook the button is only ever a hand.
    [controls setToUse:!controls.editing && (flags & CAN_USE || (playing && !(flags & CAN_HOOK)))];
    if (playing)
        [controls setPossible:flags | (flags & 12 ? CAN_PICK : 0)];
    if (g_up_taken != ((flags & 32) != 0)) { g_up_taken = !g_up_taken; jump(); }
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
