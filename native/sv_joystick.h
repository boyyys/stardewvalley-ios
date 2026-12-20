// Turns the on-screen joystick's position into walking directions. Pure logic so it can be tested off-device.
#pragma once

#include <math.h>

enum { SV_JOY_UP = 1, SV_JOY_DOWN = 2, SV_JOY_LEFT = 4, SV_JOY_RIGHT = 8 };

#define SV_JOY_DEFAULT_DEADZONE 0.40f

static inline float sv_joystick_clamp_deadzone(float deadzone) {
    if (!(deadzone >= 0.20f)) return 0.20f;
    return deadzone > 0.70f ? 0.70f : deadzone;
}

/// dx/dy run from -1 to 1 (y points down). `prev` is the last result, used so a thumb resting on a
/// boundary doesn't flicker between two directions.
static inline int sv_joystick_resolve(float dx, float dy, float deadzone, int prev) {
    float push = hypotf(dx, dy);
    if (!(push > (prev ? deadzone * 0.8f : deadzone)))
        return 0;

    int h = dx < 0 ? SV_JOY_LEFT : SV_JOY_RIGHT;
    int v = dy < 0 ? SV_JOY_UP : SV_JOY_DOWN;
    float ax = fabsf(dx), ay = fabsf(dy);
    float off_axis = atan2f(fminf(ax, ay), fmaxf(ax, ay)) * 57.29578f; // 0 = straight, 45 = exact diagonal

    // Straight lines get about 60 degrees each and diagonals about 30: lining up with a tile matters
    // more than walking diagonally.
    int was_straight = prev == SV_JOY_UP || prev == SV_JOY_DOWN || prev == SV_JOY_LEFT || prev == SV_JOY_RIGHT;
    float straight_limit = prev == 0 ? 30.0f : was_straight ? 33.0f : 27.0f;
    if (off_axis > straight_limit)
        return h | v;
    return ax >= ay ? h : v;
}

/// Whether a light push should walk instead of run.
static inline int sv_joystick_is_light_push(float dx, float dy, float deadzone, int was_light) {
    float limit = deadzone + (1.0f - deadzone) * 0.6f;
    return hypotf(dx, dy) < limit + (was_light ? 0.04f : -0.04f);
}
