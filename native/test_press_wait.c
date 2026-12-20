#include <stdio.h>
#include "sv_press_wait.h"

static int failures = 0;
static void check(int ok, const char *name) {
    printf("%s: %s\n", ok ? "PASS" : "FAIL", name);
    if (!ok) failures++;
}

int main(void) {
    sv_press_wait w = {0};
    uint32_t press, hold; int move; float x = 0, y = 0;
    const uint32_t L = 1, R = 4;

    check(!sv_press_wait_press(&w, L, 1, 0, 0) && !sv_press_wait_press(&w, L, 0, 1, 0) && !sv_press_wait_press(&w, L, 1, 1, 1),
          "Tap delay: presses in the world, without a cursor jump, or mid-press aren't held back");

    // A tap in a menu: the cursor jumps, then down and up arrive together.
    check(sv_press_wait_press(&w, L, 1, 1, 0) && sv_press_wait_release(&w, L), "Tap delay: a menu tap is held back");
    sv_press_wait_frame(&w, &press, &hold, &move, &x, &y);
    check(press == 0, "Tap delay: the game sees the cursor at the tap for a frame first");
    sv_press_wait_frame(&w, &press, &hold, &move, &x, &y);
    check(press == L && hold == 0, "Tap delay: then the click arrives, already let go");
    sv_press_wait_frame(&w, &press, &hold, &move, &x, &y);
    check(press == 0 && !move && !sv_press_wait_release(&w, L) && !sv_press_wait_move(&w, 1, 1), "Tap delay: and everything is back to normal");

    // Press and hold, then drag (e.g. a slider): moves wait until the press has landed.
    sv_press_wait_reset(&w);
    check(sv_press_wait_press(&w, L, 1, 1, 0) && sv_press_wait_move(&w, 0.3f, 0.4f) && sv_press_wait_move(&w, 0.5f, 0.6f),
          "Tap delay: a drag doesn't move the cursor before the press lands");
    sv_press_wait_frame(&w, &press, &hold, &move, &x, &y);
    sv_press_wait_frame(&w, &press, &hold, &move, &x, &y);
    check(press == L && hold == L && !move && sv_press_wait_move(&w, 0.7f, 0.8f), "Tap delay: the held press lands where the finger started");
    sv_press_wait_frame(&w, &press, &hold, &move, &x, &y);
    check(move && x == 0.7f && y == 0.8f && !sv_press_wait_move(&w, 0.9f, 0.9f), "Tap delay: then the cursor catches up with the finger");
    check(!sv_press_wait_release(&w, L), "Tap delay: lifting the finger after that is a normal release");

    // A long press turns into a right click while waiting.
    sv_press_wait_reset(&w);
    sv_press_wait_press(&w, R, 1, 1, 0);
    sv_press_wait_frame(&w, &press, &hold, &move, &x, &y);
    check(sv_press_wait_press(&w, L, 0, 1, 0), "Tap delay: a second button joins the waiting press");
    sv_press_wait_frame(&w, &press, &hold, &move, &x, &y);
    check(press == (L | R) && hold == (L | R), "Tap delay: both arrive together");
    return failures ? 1 : 0;
}
