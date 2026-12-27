// JIT mode: iOS doesn't let an app make code while it runs, unless a debugger allows it. When the
// app is opened with StikDebug and its script universal.js, ask the script for a piece of memory that
// may hold code, give it to Mono (mono/patch-mono.ps1, "Dual-Mapped W^X"), and send StikDebug away.
// Mono's JIT then does what the interpreter does otherwise; the precompiled code stays in use.
// Taken over from the Stardew app (native/bridge.m: sv_probe_ios_jit, sv_try_txm_dualmap_arena).
//
// The iPhone's memory guard (TXM) lets code run only from pages the debugger has prepared, and never
// lets them be written there. So the region is mapped twice: one view runs, the other is written.
#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#include <libkern/OSCacheControl.h>
#include <mach/mach.h>
#include <setjmp.h>
#include <signal.h>
#include <stdlib.h>
#include <sys/mman.h>
#include <sys/sysctl.h>
#include <unistd.h>

extern void mono_sv_set_jit_arena(void *runs, void *written, size_t size);
extern int csops(pid_t pid, unsigned int ops, void *useraddr, size_t usersize);
#define CS_OPS_STATUS 0u
#define CS_DEBUGGED 0x10000000u          // a debugger is or was attached

static int g_on;
static NSString *g_why = @"";
int app_jit_on(void) { return g_on; }
NSString *app_jit_why(void) { return g_why; }   // why it is off, for the label in the menu

#if defined(__arm64__)
static volatile sig_atomic_t g_nobody;

// Nobody answered: the "brk" came back to the app itself. Go on behind it.
static void on_brk(int sig, siginfo_t *info, void *context) {
    g_nobody = 1;
    ucontext_t *c = context;
    if (c && c->uc_mcontext)
        c->uc_mcontext->__ss.__pc += 4;
}

// What universal.js understands: brk #0xf00d with the wish in x16. 1: prepare this memory for code
// (x0 address, x1 size; the address comes back in x0). 0: detach.
static BOOL ask(uint64_t wish, void **memory, size_t size) {
    struct sigaction mine = { 0 }, before;
    mine.sa_sigaction = on_brk;
    mine.sa_flags = SA_SIGINFO;
    sigemptyset(&mine.sa_mask);
    sigaction(SIGTRAP, &mine, &before);
    g_nobody = 0;
    register void *x0 __asm__("x0") = memory ? *memory : NULL;
    register size_t x1 __asm__("x1") = size;
    register uint64_t x16 __asm__("x16") = wish;
    __asm__ volatile("brk #0xf00d\n" : "+r"(x0) : "r"(x1), "r"(x16) : "memory");
    sigaction(SIGTRAP, &before, NULL);
    if (memory)
        *memory = x0;
    return !g_nobody;
}

static void *second_view(void *runs, size_t size) {
    vm_address_t view = 0;
    vm_prot_t now = 0, most = 0;
    kern_return_t r = vm_remap(mach_task_self(), &view, size, 0, VM_FLAGS_ANYWHERE, mach_task_self(), (vm_address_t)runs, FALSE, &now, &most, VM_INHERIT_DEFAULT);
    if (r) {
        printf("[app] JIT: no second view of the memory (%d)\n", r);
        return NULL;
    }
    if (mprotect((void *)view, size, PROT_READ | PROT_WRITE) && vm_protect(mach_task_self(), view, size, FALSE, VM_PROT_READ | VM_PROT_WRITE)) {
        printf("[app] JIT: the second view can't be written\n");
        vm_deallocate(mach_task_self(), view, size);
        return NULL;
    }
    return (void *)view;
}

static sigjmp_buf g_back;
static void on_fault(int sig) { siglongjmp(g_back, sig); }

// Writes "return 42" through one view and runs it through the other. 0 when that works, else the
// signal it ended with, or -1.
static int try_it(void *runs, void *written) {
    static const int signals[] = { SIGSEGV, SIGBUS, SIGILL, SIGTRAP };
    enum { N = sizeof signals / sizeof *signals };
    struct sigaction mine = { 0 }, before[N];
    mine.sa_handler = on_fault;
    sigemptyset(&mine.sa_mask);
    for (int i = 0; i < N; i++)
        sigaction(signals[i], &mine, &before[i]);
    volatile int result = -1;
    int sig = sigsetjmp(g_back, 1);
    if (!sig) {
        volatile uint32_t *code = written;
        code[0] = 0x52800540;                   // mov w0, #42
        code[1] = 0xD65F03C0;                   // ret
        sys_icache_invalidate(written, 8);
        sys_icache_invalidate(runs, 8);
        result = ((int (*)(void))runs)() == 42 ? 0 : -1;
        code[0] = code[1] = 0;
        sys_icache_invalidate(written, 8);
        sys_icache_invalidate(runs, 8);
    } else
        result = sig;
    for (int i = 0; i < N; i++)
        sigaction(signals[i], &before[i], NULL);
    return result;
}

static BOOL use(void *runs, void *written, size_t size, const char *how) {
    int bad = try_it(runs, written);
    if (bad) {
        printf("[app] JIT: code in the %zu MB region doesn't run (%d)\n", size >> 20, bad);
        return NO;
    }
    mono_sv_set_jit_arena(runs, written, size);
    printf("[app] JIT: on, %zu MB %s, runs at %p, written at %p\n", size >> 20, how, runs, written);
    return YES;
}

// Memory from the debugger counts as used, all of it, so not more than needed: Calamity takes 13 MB
// (Stardew, which compiles everything, asks for 124).
static const size_t sizes[] = { APP_JIT_MB, 32 };

static BOOL with_stikdebug(void) {
    BOOL attached = NO, on = NO;
    for (size_t i = 0; i < sizeof sizes / sizeof *sizes && !on; i++) {
        size_t size = sizes[i] << 20;
        void *mine = mmap(NULL, size, PROT_READ | PROT_EXEC, MAP_ANON | MAP_PRIVATE, -1, 0);
        if (mine == MAP_FAILED)
            mine = NULL;                        // the debugger finds some
        void *runs = mine;
        CFAbsoluteTime start = CFAbsoluteTimeGetCurrent();
        if (!ask(1, &runs, size)) {
            if (mine)
                munmap(mine, size);
            break;
        }
        attached = YES;
        printf("[app] JIT: StikDebug prepared %zu MB in %.1f s\n", size >> 20, CFAbsoluteTimeGetCurrent() - start);
        if (runs == NULL)
            runs = mine;
        if (runs == NULL || runs == (void *)0xE0000069) {   // the script's "failed"
            if (mine)
                munmap(mine, size);
            continue;
        }
        void *written = second_view(runs, size);
        on = written && use(runs, written, size, "from StikDebug");
        if (!on) {
            if (written)
                vm_deallocate(mach_task_self(), (vm_address_t)written, size);
            vm_deallocate(mach_task_self(), (vm_address_t)runs, size);
        }
    }
    if (attached)
        ask(0, NULL, 0);                        // from here on it would only slow the game down
    if (!on)
        g_why = attached ? @"StikDebug's memory didn't work" : @"StikDebug ran without universal.js";
    return on;
}

#if TARGET_OS_SIMULATOR
// The simulated iPhone has no guard; for the test a region that is mapped twice in the same way.
static BOOL for_the_test(void) {
    size_t size = sizes[0] << 20;
    vm_address_t runs = 0;
    if (vm_allocate(mach_task_self(), &runs, size, VM_FLAGS_ANYWHERE))
        return NO;
    void *written = second_view((void *)runs, size);
    return written && !vm_protect(mach_task_self(), runs, size, FALSE, VM_PROT_READ | VM_PROT_EXECUTE) && use((void *)runs, written, size, "for the test");
}
#endif
#endif

// To be called before Mono starts. Whether Mono has a region for its JIT now.
int app_jit_start(void) {
    uint32_t flags = 0;
    BOOL debugged = !csops(getpid(), CS_OPS_STATUS, &flags, sizeof flags) && (flags & CS_DEBUGGED);
    int major = (int)NSProcessInfo.processInfo.operatingSystemVersion.majorVersion;
#if defined(__arm64__)
#if TARGET_OS_SIMULATOR
    if (getenv("APP_TEST_JIT") && *getenv("APP_TEST_JIT"))
        g_on = for_the_test();
#else
    if (!debugged)
        g_why = @"open the app with StikDebug for JIT";
    else if (major < 26)
        g_why = @"JIT needs iOS 26 or newer";
    else
        g_on = with_stikdebug();
#endif
#endif
    printf("[app] engine: %s (iOS %d, opened by a debugger: %s)%s%s\n", g_on ? "precompiled code + JIT" : "precompiled code + interpreter",
        major, debugged ? "yes" : "no", g_why.length ? "; " : "", g_why.UTF8String);
    return g_on;
}
