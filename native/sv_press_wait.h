// Holds a mouse press in a menu back until the game has seen the cursor at the new spot for a frame.
// Some mod menus (Generic Mod Config Menu, for one) decide what was clicked from where the cursor was
// the frame before, so a tap that moves the cursor and presses at once would hit the wrong thing.
// Pure logic so it can be tested off-device; sdl_shim.m calls it under its input lock.
#pragma once

#include <stdint.h>

typedef struct {
    uint32_t waiting;   // buttons whose press is being held back
    uint32_t let_go;    // ...of those, ones already released again
    int frames;         // frames waited so far
    int hold_moves;     // keep the cursor still until the press has been seen
    int has_move;
    float move_x, move_y;
} sv_press_wait;

#define SV_PRESS_WAIT_FRAMES 2

/// Returns 1 if the press must wait (the caller then doesn't apply it).
static inline int sv_press_wait_press(sv_press_wait *w, uint32_t mask, int cursor_jumped, int in_menu, int buttons_busy) {
    if (w->waiting == 0 && !(cursor_jumped && in_menu && !buttons_busy))
        return 0;
    if (w->waiting == 0) {
        w->frames = 0;
        w->has_move = 0;
    }
    w->waiting |= mask;
    w->let_go &= ~mask;
    w->hold_moves = 1;
    return 1;
}

/// Returns 1 if the release belongs to a waiting press (the caller then doesn't apply it).
static inline int sv_press_wait_release(sv_press_wait *w, uint32_t mask) {
    if ((w->waiting & mask) == 0)
        return 0;
    w->let_go |= mask;
    return 1;
}

/// Returns 1 if the cursor must stay put for now; the newest position is applied later.
static inline int sv_press_wait_move(sv_press_wait *w, float x, float y) {
    if (!w->hold_moves)
        return 0;
    w->has_move = 1;
    w->move_x = x;
    w->move_y = y;
    return 1;
}

/// Call once per frame. *press gets the buttons to press now (all latched for at least one frame),
/// *hold the ones of those still held down; *apply_move says whether to move the cursor to *x, *y.
static inline void sv_press_wait_frame(sv_press_wait *w, uint32_t *press, uint32_t *hold, int *apply_move, float *x, float *y) {
    *press = 0;
    *hold = 0;
    *apply_move = 0;
    if (w->waiting != 0) {
        if (++w->frames < SV_PRESS_WAIT_FRAMES)
            return;
        *press = w->waiting;
        *hold = w->waiting & ~w->let_go;
        w->waiting = 0;
        w->let_go = 0;
        return; // moves stay held one more frame, so the press lands where it was aimed
    }
    if (w->hold_moves) {
        w->hold_moves = 0;
        if (w->has_move) {
            w->has_move = 0;
            *apply_move = 1;
            *x = w->move_x;
            *y = w->move_y;
        }
    }
}

static inline void sv_press_wait_reset(sv_press_wait *w) {
    w->waiting = 0;
    w->let_go = 0;
    w->frames = 0;
    w->hold_moves = 0;
    w->has_move = 0;
}
