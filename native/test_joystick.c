#include <stdio.h>
#include "sv_joystick.h"

static int failures = 0;
static void check(int ok, const char *name) {
    printf("%s: %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok) failures++;
}
static int at(float degrees, float push, float deadzone, int prev) {
    float r = degrees / 57.29578f;
    return sv_joystick_resolve(cosf(r) * push, sinf(r) * push, deadzone, prev);
}

int main(void) {
    const float dz = SV_JOY_DEFAULT_DEADZONE;
    check(at(0, 0.39f, dz, 0) == 0 && at(45, 0.39f, dz, 0) == 0 && at(0, 0.41f, dz, 0) == SV_JOY_RIGHT,
          "Joystick: nothing happens inside the dead zone, in any direction");
    check(at(0, 0.35f, dz, SV_JOY_RIGHT) == SV_JOY_RIGHT && at(0, 0.30f, dz, SV_JOY_RIGHT) == 0,
          "Joystick: easing off a little doesn't stutter, letting go stops");

    int straight = 1;
    const int dirs[4] = { SV_JOY_RIGHT, SV_JOY_DOWN, SV_JOY_LEFT, SV_JOY_UP };
    for (int d = 0; d < 4; d++)
        for (int wobble = -29; wobble <= 29; wobble++)
            straight &= at(d * 90.0f + wobble, 1.0f, dz, 0) == dirs[d];
    check(straight, "Joystick: a thumb up to 29 degrees off still goes straight");
    check(at(45, 1, dz, 0) == (SV_JOY_RIGHT | SV_JOY_DOWN) && at(135, 1, dz, 0) == (SV_JOY_LEFT | SV_JOY_DOWN) &&
          at(225, 1, dz, 0) == (SV_JOY_LEFT | SV_JOY_UP) && at(315, 1, dz, 0) == (SV_JOY_RIGHT | SV_JOY_UP),
          "Joystick: all four diagonals still work");

    int prev = at(28, 1, dz, 0), changes = 0;
    for (int i = 0; i < 100; i++) {
        int now = at(i % 2 ? 28 : 32, 1, dz, prev);
        changes += now != prev;
        prev = now;
    }
    check(changes == 0, "Joystick: resting on a boundary doesn't flicker");

    check(sv_joystick_clamp_deadzone(0) == 0.20f && sv_joystick_clamp_deadzone(5) == 0.70f &&
          sv_joystick_clamp_deadzone(NAN) == 0.20f && sv_joystick_clamp_deadzone(0.5f) == 0.5f,
          "Joystick: dead zone setting stays in range");
    check(sv_joystick_is_light_push(0.5f, 0, dz, 0) && !sv_joystick_is_light_push(1, 0, dz, 0) &&
          !sv_joystick_is_light_push(1, 0, dz, 1) && !sv_joystick_is_light_push(1, 0, 0.70f, 1),
          "Joystick: a light push walks and a full push always runs");
    return failures ? 1 : 0;
}
