// Touch controls: pixel-style sticks and buttons over the game, in the colours of its panels, shown
// only while playing.
// They drive an SDL virtual game controller, so Terraria handles them with its own complete
// controller support; the buttons below are its default controller layout. Everywhere else on the
// screen, and in every menu, a touch is a mouse click as SDL delivers it.
//
// TerrariaHost calls app_frame every few frames, on the main thread.
#import "controls.h"
#include "controls_art.h"
#include <string.h>

extern int SDL_JoystickAttachVirtual(int type, int axes, int buttons, int hats);
extern void *SDL_JoystickOpen(int index);
extern int SDL_JoystickSetVirtualAxis(void *joystick, int axis, short value);
extern int SDL_JoystickSetVirtualButton(void *joystick, int button, unsigned char value);

enum { AXIS_LEFT_X, AXIS_LEFT_Y, AXIS_RIGHT_X, AXIS_RIGHT_Y, AXIS_LEFT_TRIGGER, AXIS_RIGHT_TRIGGER };
enum { PAD_A, PAD_B, PAD_X, PAD_Y, PAD_BACK, PAD_GUIDE, PAD_START, PAD_LEFT_STICK, PAD_RIGHT_STICK, PAD_LB, PAD_RB };
#define TRIGGER 100   // a trigger instead of a button: TRIGGER + axis

static void *g_pad;
PadLook g_look = { 1, 0, NO, YES, BLUE, YES, 0.2, YES, 0.55, NO, YES };

// The game looks at the controls once for every picture. When one takes long, a quick tap comes and goes
// between two looks: so a press stays until it was seen a few times.
enum { LOOKS = 3 };
static int g_unseen[32], g_unseen_trigger[2];      // looks still to come
static BOOL seen_now(int *left) { return *left > 0 && (*left)--; }

static void set_axis(int axis, CGFloat value) {
    static CGFloat last[2];
    if (axis >= AXIS_LEFT_TRIGGER) {
        CGFloat *was = &last[axis - AXIS_LEFT_TRIGGER];
        if (value > 0 && *was <= 0) g_unseen_trigger[axis - AXIS_LEFT_TRIGGER] = LOOKS;
        *was = value;
    }
    SDL_JoystickSetVirtualAxis(g_pad, axis, (short)(MAX(-1, MIN(1, value)) * 32767));
}

static void set_button(int button, BOOL down) {
    if (button >= TRIGGER)
        set_axis(button - TRIGGER, down ? 1 : -1);
    else {
        if (down) g_unseen[button] = LOOKS;
        SDL_JoystickSetVirtualButton(g_pad, button, down);
    }
}

// ---- what a push of a stick means --------------------------------------------------------------------------
// Two things are taken off a stick before the game acts on it (measured by the practice player): FNA
// cuts 24 % of the left and 27 % of the right one off each axis, and the game walks from a quarter of
// the rest, up and down from 0.4. So a stick had to be pushed 45 %, and aiming snapped to the axes. Here
// that is put back: what gets through is what is meant.
static CGFloat through(CGFloat v, int axis) {
    CGFloat cut = axis < AXIS_RIGHT_X ? 7849 / 32768.0 : 8689 / 32768.0;
    return v == 0 ? 0 : (v > 0 ? 1 : -1) * (cut + (1 - cut) * MIN(1, fabs(v)));
}
// Past the dead zone he walks at once.
static void walked(CGFloat x, CGFloat y, CGFloat *ox, CGFloat *oy) {
    CGFloat n = hypot(x, y), out = n <= g_look.dead ? 0 : 0.27 + 0.73 * (MIN(n, 1) - g_look.dead) / (1 - g_look.dead);
    *ox = through(n > 0 ? x / n * out : 0, AXIS_LEFT_X);
    *oy = through(n > 0 ? y / n * out : 0, AXIS_LEFT_Y);
}
static void aimed(CGFloat x, CGFloat y, CGFloat *ox, CGFloat *oy) {
    CGFloat n = hypot(x, y), out = n <= g_look.dead ? 0 : MAX(0.08, (MIN(n, 1) - g_look.dead) / (1 - g_look.dead));
    *ox = through(n > 0 ? x / n * out : 0, AXIS_RIGHT_X);
    *oy = through(n > 0 ? y / n * out : 0, AXIS_RIGHT_Y);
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
static CFTimeInterval g_real_used = -1, g_touched;      // the last use of a real controller, and the last touch
static BOOL g_stick, g_hit, g_locked, g_manual, g_blocks, g_pad_hits;
static CGFloat g_aim_x, g_aim_y, g_facing = 1;
static BOOL stick_hits(void) { return g_stick && (!g_manual || !g_blocks || hypot(g_aim_x, g_aim_y) > 0.75); }
static void aim(void) {
    BOOL ahead = g_hit && !g_stick && !g_locked && !g_manual;
    CGFloat x, y;
    aimed(g_stick ? g_aim_x : ahead ? g_facing * 0.7 : 0, g_stick ? g_aim_y : 0, &x, &y);
    set_axis(AXIS_RIGHT_X, x);
    set_axis(AXIS_RIGHT_Y, y);
    set_axis(AXIS_RIGHT_TRIGGER, stick_hits() || g_hit ? 1 : -1);
}
// 1: the right stick hits, 2: the hit button or a controller's does. Host/GameActions.cs keeps every
// weapon swinging.
int app_hitting(void) { return (stick_hits() ? 1 : 0) | (g_hit || g_pad_hits ? 2 : 0); }

// The practice player's thumb on the right stick (terraria-scout/client/AutoPlay.cs).
void app_test_stick(float x, float y, int held) { g_touched = CACurrentMediaTime(); g_stick = held; g_aim_x = x; g_aim_y = y; aim(); }

// ---- walking and jumping ---------------------------------------------------------------------------
// Pushing the left stick up jumps, for as long as it stays up, standing or walking; the jump button does
// too. Not where the game has another use for up: climbing a rope, turning gravity round. After that it
// takes a new push, or the player would jump off the end of every rope.
static BOOL g_jump, g_up, g_up_taken, g_up_spent;
static void jump(void) {
    if (g_up_taken) g_up_spent = g_up;
    set_axis(AXIS_LEFT_TRIGGER, g_jump || (g_up && !g_up_spent) ? 1 : -1);
}
// How far it is pushed, 0 to 1 each way.
static void walk(CGFloat x, CGFloat y) {
    CGFloat n = hypot(x, y), ox, oy;
    walked(x, y, &ox, &oy);
    set_axis(AXIS_LEFT_X, ox);
    set_axis(AXIS_LEFT_Y, oy);
    // Down again needs a little less, or it would flutter at the line.
    g_up = g_look.upJumps && n > g_look.dead && -y >= g_look.jumpAt - (g_up ? 0.08 : 0);
    if (!g_up) g_up_spent = NO;
    jump();
}
void app_test_walk(float x, float y) { g_touched = CACurrentMediaTime(); walk(x, y); }     // the practice player's thumb on the left stick

// ---- real controllers ----------------------------------------------------------------------------------
// Terraria only listens to the first controller it finds, and that can be the touch buttons', a real one
// or the one the simulator makes up. So FNA asks here (pinvoke_override in main.m), and every controller
// answers with what all of them do, whichever was there first and whatever is plugged in later.
//
// While playing, their buttons mean what most games do with them: A jumps (in Terraria's own layout the
// left trigger does). In the inventory, the menus and on the map they are the game's own, and always in
// the game's own layout, which can be chosen in the menu.
extern int SDL_NumJoysticks(void), SDL_JoystickGetDeviceInstanceID(int index);
extern int SDL_JoystickInstanceID(void *joystick);
extern void *SDL_GameControllerFromInstanceID(int instance);
extern short SDL_GameControllerGetAxis(void *controller, int axis);
extern unsigned char SDL_GameControllerGetButton(void *controller, int button);
extern const char *SDL_GameControllerName(void *controller);

enum { PAD_UP = 11, PAD_DOWN, PAD_LEFT, PAD_RIGHT, PAD_BUTTONS = 21, PAD_AXES = 6 };
static CGFloat g_real_axis[PAD_AXES];             // what they add, after the layout
static BOOL g_real_button[PAD_BUTTONS];
static int g_reals, g_playing;
static char g_real_name[64];

static void look_at_controllers(void) {
    static CFTimeInterval last;
    static BOOL was[PAD_BUTTONS + 2], stale[PAD_BUTTONS + 2];
    static int wasPlaying = -1;
    CFTimeInterval now = CACurrentMediaTime();
    if (now - last < 0.002)                       // FNA asks for one thing after the other
        return;
    last = now;
    CGFloat axis[PAD_AXES] = { 0 };
    BOOL button[PAD_BUTTONS + 2] = { 0 };         // the last two: the triggers
    int touch = g_pad ? SDL_JoystickInstanceID(g_pad) : -1, reals = 0;
    for (int i = 0, n = SDL_NumJoysticks(); i < n; i++) {
        int id = SDL_JoystickGetDeviceInstanceID(i);
        void *c = id >= 0 && id != touch ? SDL_GameControllerFromInstanceID(id) : NULL;
        if (!c)
            continue;
        if (!reals++) {
            const char *name = SDL_GameControllerName(c);
            snprintf(g_real_name, sizeof g_real_name, "%s", name ? name : "Controller");
        }
        for (int a = 0; a < PAD_AXES; a++) {
            CGFloat v = MAX(-1, SDL_GameControllerGetAxis(c, a) / 32767.0);
            if (fabs(v) > fabs(axis[a])) axis[a] = v;
        }
        for (int b = 0; b < PAD_BUTTONS; b++)
            if (SDL_GameControllerGetButton(c, b)) button[b] = YES;
    }
    g_reals = reals;
    if (!reals) g_real_used = -1;                 // plugged in again it starts at rest
    button[PAD_BUTTONS] = axis[AXIS_LEFT_TRIGGER] > 0.3;
    button[PAD_BUTTONS + 1] = axis[AXIS_RIGHT_TRIGGER] > 0.3;
    BOOL used = hypot(axis[0], axis[1]) > 0.5 || hypot(axis[2], axis[3]) > 0.5;
    // What was pressed for a window is not also pressed in the world, or the other way round.
    BOOL moved = wasPlaying != g_playing;
    wasPlaying = g_playing;
    for (int b = 0; b < PAD_BUTTONS + 2; b++) {
        used |= button[b];
        if (moved && was[b]) stale[b] = YES;
        if (!button[b]) stale[b] = NO;
    }
    if (used) g_real_used = now;

    BOOL own = !g_playing || g_look.gamesLayout;
#define on(b) (button[b] && !stale[b])
#define pressed(b) (on(b) && !was[b])
    CGFloat out[PAD_AXES];
    walked(axis[0], axis[1], &out[0], &out[1]);
    aimed(axis[2], axis[3], &out[2], &out[3]);
    BOOL hits = on(PAD_BUTTONS + 1), left = on(PAD_BUTTONS);
    out[4] = left ? own ? axis[4] : 0 : 0;
    out[5] = hits ? g_playing ? 1 : axis[5] : 0;
    BOOL to[PAD_BUTTONS] = { 0 };
    for (int b = 0; b < PAD_BUTTONS; b++)
        to[b] = on(b);
    if (!own) {
        out[4] = on(PAD_A);                                   // jumps
        to[PAD_B] = on(PAD_B) || left;                        // hook, open, talk
        to[PAD_X] = on(PAD_RIGHT_STICK) || on(PAD_DOWN);      // lock on
        to[PAD_A] = on(PAD_UP);                               // the mount
        to[PAD_RIGHT_STICK] = to[PAD_UP] = to[PAD_DOWN] = to[PAD_LEFT] = to[PAD_RIGHT] = NO;
        if (pressed(PAD_X)) g_pressed |= DO_HEAL;
        if (pressed(PAD_LEFT)) g_pressed |= DO_MANA;
        if (pressed(PAD_RIGHT)) g_pressed |= DO_BUFF;
    }
#undef on
#undef pressed
    // Attacking without aiming goes where he walks, as with the hit button.
    if (fabs(axis[0]) > 0.3) g_facing = axis[0] > 0 ? 1 : -1;
    if (g_playing && hits && out[2] == 0 && out[3] == 0 && !g_locked && !g_manual)
        out[2] = through(g_facing * 0.6, AXIS_RIGHT_X);
    g_pad_hits = g_playing && hits;
    memcpy(g_real_axis, out, sizeof out);
    memcpy(g_real_button, to, sizeof to);
    memcpy(was, button, sizeof was);
}
static void *touch_controller(void) { return g_pad ? SDL_GameControllerFromInstanceID(SDL_JoystickInstanceID(g_pad)) : NULL; }
short app_pad_axis(void *controller, int axis) {
    look_at_controllers();
    void *touch = touch_controller();
    CGFloat a = touch ? SDL_GameControllerGetAxis(touch, axis) / 32767.0 : 0, b = axis >= 0 && axis < PAD_AXES ? g_real_axis[axis] : 0;
    if (axis >= AXIS_LEFT_TRIGGER && axis <= AXIS_RIGHT_TRIGGER && seen_now(&g_unseen_trigger[axis - AXIS_LEFT_TRIGGER])) a = 1;
    return (short)(MAX(-1, MIN(1, fabs(b) > fabs(a) ? b : a)) * 32767);
}
unsigned char app_pad_button(void *controller, int button) {
    look_at_controllers();
    void *touch = touch_controller();
    BOOL unseen = button >= 0 && button < PAD_BUTTONS && seen_now(&g_unseen[button]);
    return unseen || (touch && SDL_GameControllerGetButton(touch, button)) || (button >= 0 && button < PAD_BUTTONS && g_real_button[button]);
}
// 1: one is connected, 2: it was used after the last touch.
int app_controller(void) { return !g_reals ? 0 : g_real_used > g_touched ? 3 : 1; }
NSString *controller_name(void) { return g_reals ? @(g_real_name) : nil; }

// ---- a finger on the game itself ----------------------------------------------------------------------------
extern unsigned SDL_GetMouseState(int *x, int *y);
static BOOL g_in_bag;                              // the inventory is open, see in_bag()
CGFloat app_inset(void);
static BOOL g_builds, g_tool, g_reach, g_pinching;     // see building()
static int g_test_x, g_test_y, g_test = -1;      // the practice player's finger: 1 down, 0 up
// The same for a finger on the game itself: SDL tells of each one here the moment it lands.
extern void SDL_AddEventWatch(int (*watch)(void *, void *), void *data);
extern int SDL_PushEvent(void *event);
enum { SDL_MOUSEBUTTONDOWN = 0x401, SDL_MOUSEBUTTONUP };
typedef union { struct { unsigned type, time, window, which; unsigned char button, state, clicks, pad; int x, y; }; char size[128]; } MouseEvent;
static struct { int looks, x, y; } g_landed;
static BOOL g_gone;                                // that finger has left already: it doesn't rest there
static int finger_lands(void *data, void *event) {
    MouseEvent *e = event;
    if (e->type == SDL_MOUSEBUTTONDOWN && e->button == 1) {
        g_landed.looks = 4;
        g_landed.x = e->x; g_landed.y = e->y;
    }
    return 1;
}
// For the practice player: a press that is over at once, of a button (100 + a trigger) or on the game.
void app_test_press(int button) { set_button(button, YES); set_button(button, NO); }
void app_test_tap(int x, int y) {
    MouseEvent e = { .type = SDL_MOUSEBUTTONDOWN, .button = 1, .state = 1, .clicks = 1, .x = x, .y = y };
    g_test = -1;
    SDL_PushEvent(&e);
    e.type = SDL_MOUSEBUTTONUP; e.state = 0;
    SDL_PushEvent(&e);
}
void app_test_touch(int x, int y, int down) { g_test_x = x; g_test_y = y; g_test = down; }

// With a tool or a block in hand a touch in the world shows the magnifier, and:
//   a short tap uses the item once, where the finger was;
//   sliding only aims: it is used once where the finger leaves, or, with a tool, also when it rests there;
//   resting from the start goes on using it, also while the finger then moves on.
// The hotbar and the minimap get their taps as they are.
static struct { BOOL down, uses, slid, plain; CFTimeInterval since, rest, click; int looks, x, y, fromX, fromY; } g_build;
static unsigned building(unsigned raw, int *x, int *y) {
    static struct { CFTimeInterval at; int x, y; } path[8];
    static int steps;
    CFTimeInterval now = CACurrentMediaTime();
    BOOL down = raw & 1;
    if (down && !g_build.down) {
        CGSize s = UIScreen.mainScreen.bounds.size;
        CGFloat w = MAX(s.width, s.height), pt = MIN(s.width, s.height) / 720, inset = app_inset();
        g_build.plain = (*x < inset + 470 * pt && *y < 80 * pt) || (*x > w - inset - 292 * pt && *y < 360 * pt);
        g_build.uses = g_build.slid = NO;
        g_build.since = g_build.rest = now;
        g_build.fromX = *x; g_build.fromY = *y;
        steps = 0;
    }
    if (down) {
        path[steps++ % 8] = (typeof(path[0])){ now, *x, *y };
        if (hypot(*x - g_build.fromX, *y - g_build.fromY) > 6) {
            g_build.slid = YES;
            g_build.rest = now;
            g_build.fromX = *x; g_build.fromY = *y;
        }
        if (g_pinching) g_build.uses = NO;
        else if (!g_gone && !g_build.uses && !g_build.plain && now - g_build.rest > (g_build.slid ? 0.5 : 0.28) && (g_tool || !g_build.slid)) {
            g_build.uses = YES;
            [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
        }
        g_build.x = *x; g_build.y = *y;
    } else if (g_build.down) {
        g_build.click = g_build.uses || g_build.plain || g_pinching ? 0 : now + 0.12;
        g_build.looks = 4;                       // and at least this many looks at the mouse
        // A finger rolls a little when it leaves: where it was just before counts.
        for (int i = steps - 1; i >= 0 && i >= steps - 8; i--) {
            g_build.x = path[i % 8].x; g_build.y = path[i % 8].y;
            if (now - path[i % 8].at > 0.05) break;
        }
        g_build.uses = NO;
    }
    g_build.down = down;
    if (g_build.plain && down)
        return raw;
    BOOL clicks = !down && g_build.click > 0 && (now < g_build.click || g_build.looks > 0);
    g_build.looks--;
    if (clicks) { *x = g_build.x; *y = g_build.y; }
    return (raw & ~1u) | (g_build.uses || clicks ? 1 : 0);
}

// ---- a finger in the inventory ------------------------------------------------------------------------------
// Its slots are 29 points wide, less than a fingertip. So there a finger that is down only points, and the
// magnifier shows at what:
//   it clicks where it leaves, also when it slid there from another slot;
//   resting from the start is a right click: opens bags, splits stacks, puts equipment on.
// Outside the slots a right click throws what the pointer holds. So there a finger that rests with a block or
// a tool uses it for as long as it is down, as without the inventory (app_outside).
static int g_draws;                                // pictures shown so far
void controls_drawn(void) { g_draws++; }
static struct { BOOL inside, down, off, slid, right, uses; CFTimeInterval since; int looks, drawn, x, y, fromX, fromY; } g_bag;
static BOOL g_outside;                             // the pointer is not on the interface, and a block or tool is in hand
void app_outside(int now) { g_outside = now != 0; }
static struct { BOOL world; int x, y; } g_clicks[4];   // still to come
static int g_click_count, g_click_step;

static unsigned in_bag(unsigned raw, int *x, int *y) {
    static struct { CFTimeInterval at; int x, y; } path[8];
    static int steps, drawn, restX, restY;
    static BOOL rests;
    static CFTimeInterval pressed;
    CFTimeInterval now = CACurrentMediaTime();
    BOOL down = raw & 1;
    if (!g_bag.inside) {
        memset(&g_bag, 0, sizeof g_bag);
        g_bag.inside = YES;
        g_bag.down = g_bag.off = down;             // already down when the bag opened: no tap
        g_click_count = g_click_step = 0;
        rests = NO;
    }
    if (down) {
        if (!g_bag.down) {
            g_bag.slid = g_bag.right = g_bag.uses = NO;
            g_bag.since = now;
            g_bag.looks = steps = 0;
            g_bag.fromX = *x; g_bag.fromY = *y;
        }
        path[steps++ % 8] = (typeof(path[0])){ now, *x, *y };
        g_bag.x = *x; g_bag.y = *y;
        if (g_pinching) g_bag.off = YES;
        if (hypot(*x - g_bag.fromX, *y - g_bag.fromY) > 10) g_bag.slid = YES;
        if (g_pinching) g_bag.uses = NO;
        if (!g_gone && !g_bag.off && !g_bag.slid && !g_bag.right && !g_bag.uses && now - g_bag.since > (g_outside ? 0.28 : 0.4)) {
            if (g_outside) g_bag.uses = YES;
            else g_bag.right = YES;
            g_bag.drawn = g_draws;
            [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
        }
    } else if (g_bag.down) {
        // A finger rolls a little when it leaves: where it was just before counts.
        for (int i = steps - 1; i >= 0 && i >= steps - 8; i--) {
            g_bag.x = path[i % 8].x; g_bag.y = path[i % 8].y;
            if (now - path[i % 8].at > 0.05) break;
        }
        if (!g_bag.off && !g_bag.right && !g_bag.uses && g_click_count < 4) {
            g_clicks[g_click_count].world = g_outside;
            g_clicks[g_click_count].x = g_bag.x; g_clicks[g_click_count++].y = g_bag.y;
            static int told;
            if (told++ < 40) printf("[app] bag: %s at %d,%d after %.2f s\n", g_bag.slid ? "slid, lifted" : "tap", g_bag.x, g_bag.y, now - g_bag.since);
        }
        g_bag.off = g_bag.uses = NO;
        restX = g_bag.x; restY = g_bag.y;
        rests = YES;
    }
    g_bag.down = down;
    raw &= ~5u;
    // The game takes a click when it draws, and some pictures take long: so the pointer is there for one
    // picture, then the button is down for one. The game looks for the pointer only when it moves (after a
    // controller, or the joystick, it has put it somewhere else): so it moves by a point in between.
    if (g_click_count) {
        if (!g_click_step) { g_click_step = 1; drawn = g_draws; }
        else if (g_draws != drawn && !(g_click_step == 2 && g_clicks[0].world && now - pressed < 0.12)) {
            if (++g_click_step == 2) pressed = now;
            drawn = g_draws;
        }
        if (g_click_step < 3) {
            *x = g_clicks[0].x + (g_click_step == 1); *y = g_clicks[0].y;
            return raw | (g_click_step == 2 ? 1 : 0);
        }
        g_click_step = 0;
        memmove(g_clicks, g_clicks + 1, sizeof g_clicks - sizeof g_clicks[0]);
        g_click_count--;
    }
    if (g_bag.right) {
        if (down || g_draws == g_bag.drawn) { *x = g_bag.fromX; *y = g_bag.fromY; return raw | 4; }
        g_bag.right = NO;
    }
    if (down && g_bag.uses) return raw | 1;
    if (down) { if (++g_bag.looks == 2) ++*x; }
    else if (rests) { *x = restX; *y = restY; }    // what was tapped stays named
    return raw;
}

// Anywhere else a finger is the mouse's button. Also there a press lasts until a picture was drawn with it.
static unsigned until_drawn(unsigned raw, int *x, int *y) {
    static BOOL was;
    static int drawn, lastX, lastY;
    if (raw & 1) {
        if (!was) drawn = g_draws;
        lastX = *x; lastY = *y;
    } else if (was && g_draws == drawn) {
        *x = lastX; *y = lastY;
        return raw | 1;
    }
    was = raw & 1;
    return raw;
}

// FNA asks here for the mouse (pinvoke_override in main.m).
unsigned app_mouse(int *x, int *y) {
    unsigned raw = SDL_GetMouseState(x, y);
    g_gone = NO;
    if (raw & 1) g_landed.looks = 0;
    else if (g_landed.looks > 0) { g_gone = YES; g_landed.looks--; *x = g_landed.x; *y = g_landed.y; raw |= 1; }
    if (g_test >= 0) { *x = g_test_x; *y = g_test_y; raw = g_test; }
    BOOL builds = g_playing && g_builds && g_look.magnifier;
    if (!builds) {
        g_build.down = g_build.uses = NO;
        g_build.click = 0;
    }
    if (g_in_bag)
        return in_bag(raw, x, y);
    g_bag.inside = g_bag.down = NO;
    return until_drawn(builds ? building(raw, x, y) : raw, x, y);
}

BOOL controls_point_in_bag(void) { return g_bag.down; }
// Whether a finger points at something now that the magnifier shows. In the inventory not for a quick tap.
BOOL app_magnifies(CGPoint *finger, BOOL *reach) {
    if (g_bag.down) {
        *finger = CGPointMake(g_bag.x, g_bag.y);
        *reach = YES;
        return g_look.magnifier && !g_bag.off && !g_pinching && (g_bag.slid || CACurrentMediaTime() - g_bag.since > 0.15);
    }
    *finger = CGPointMake(g_build.x, g_build.y);
    *reach = g_reach;
    return g_build.down && !g_build.plain && !g_pinching;
}

// ---- what every control has -----------------------------------------------------------------------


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
    BOOL _controller;              // a real one is in use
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
- (int)mode { return _editor ? (_editsMap ? 3 : 1) : _controller && _state ? -1 : _state; }
// While a real controller is used there is nothing on the screen but the game; a touch brings it back.
- (void)setController:(BOOL)used {
    if (_controller == used)
        return;
    _controller = used;
    [self refresh];
}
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
        @"colour": @(g_look.colour), @"onlyUsable": @(g_look.onlyUsable), @"dead": @(g_look.dead), @"upJumps": @(g_look.upJumps), @"jumpAt": @(g_look.jumpAt),
        @"gamesLayout": @(g_look.gamesLayout), @"magnifier": @(g_look.magnifier), @"each": each } forKey:SAVED];
}
static CGFloat within(NSNumber *n, CGFloat low, CGFloat high, CGFloat without) {
    return [n isKindOfClass:NSNumber.class] ? MAX(low, MIN(high, n.doubleValue)) : without;
}
- (void)load {
    NSDictionary *d = [NSUserDefaults.standardUserDefaults dictionaryForKey:SAVED];
    g_look = (PadLook){ within(d[@"size"], 0.6, 1.6, 1), within(d[@"see"], 0, 0.85, 0), within(d[@"noSticks"], 0, 1, 0) != 0, within(d[@"grid"], 0, 1, 1) != 0,
        (unsigned)within(d[@"colour"], 0, 0xFFFFFF, BLUE), within(d[@"onlyUsable"], 0, 1, 1) != 0,
        within(d[@"dead"], 0.05, 0.6, 0.2), within(d[@"upJumps"], 0, 1, 1) != 0, within(d[@"jumpAt"], 0.2, 0.95, 0.55), within(d[@"gamesLayout"], 0, 1, 0) != 0,
        within(d[@"magnifier"], 0, 1, 1) != 0 };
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
    g_pinching = g.state == UIGestureRecognizerStateBegan || g.state == UIGestureRecognizerStateChanged;
    if (_state == 1 || _state == 3)
        g_pinch *= g.scale;
    g.scale = 1;
}
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)g shouldReceiveTouch:(UITouch *)touch { return ![touch.view isDescendantOfView:self]; }
- (BOOL)gestureRecognizer:(UIGestureRecognizer *)g shouldRecognizeSimultaneouslyWithGestureRecognizer:(UIGestureRecognizer *)o { return YES; }
// Anything that isn't a control goes to the game; while the menu is open, nothing does.
- (UIView *)hitTest:(CGPoint)point withEvent:(UIEvent *)event {
    g_touched = CACurrentMediaTime();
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
UIView *controls_place(void) { return controls.superview; }
void app_test_edit(int open) { controls.editing = open != 0; }   // the practice player's

// playing: 0 menus, 1 in the world, 2 the inventory or another window is open, 3 the full map is open
// flags: 1 the inventory is open, 2 the game's lock-on is active, 4 the cross is moved by hand (no smart
// cursor), 8 a tool or a block is in hand, 16 next to something to open or somebody to talk to, 32 the
// game has its own use for up; and what is possible now: 64 a hook to throw, 128 a mount to get on or
// off, 256 to heal, 512 to refill mana, 1024 to drink other potions, 2048 an enemy to lock on, 4096
// something in hand that does anything (the names above: CAN_...); 16384 the block the pointer is on is
// within reach, 32768 it is a tool that is in hand, 65536 somebody is talking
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
        SDL_AddEventWatch(finger_lands, NULL);
        UIView *game = window.rootViewController.view;
        controls = [[ControlsView alloc] initWithFrame:game.bounds];
        [game addSubview:controls];
        UIPinchGestureRecognizer *pinch = [[UIPinchGestureRecognizer alloc] initWithTarget:controls action:@selector(pinched:)];
        pinch.cancelsTouchesInView = NO;
        pinch.delegate = controls;
        [game addGestureRecognizer:pinch];
    }
    g_playing = playing == 1 && !controls.editing;
    g_builds = (flags & 8) && !(flags & 65536);
    g_tool = flags & 32768;
    g_reach = flags & 16384;
    look_at_controllers();
    BOOL used = app_controller() == 3;
    [controls setController:used];
    static BOOL awake;
    if (awake != used) {                          // nobody touches the screen now: it must not go dark
        awake = used;
        UIApplication.sharedApplication.idleTimerDisabled = used;
        printf("[app] controller %s: %s\n", used ? "in use" : "at rest", g_real_name);
    }
    controls.state = g_pad ? playing : 0;
    // Without a hook the button is only ever a hand.
    [controls setToUse:!controls.editing && (flags & CAN_USE || (playing && !(flags & CAN_HOOK)))];
    if (playing)
        [controls setPossible:flags | (flags & 12 ? CAN_PICK : 0)];
    if (g_up_taken != ((flags & 32) != 0)) { g_up_taken = !g_up_taken; jump(); }
    g_in_bag = playing == 2 && (flags & 1);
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
