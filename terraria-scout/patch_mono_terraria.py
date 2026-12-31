#!/usr/bin/env python3
"""Changes to Mono for the Terraria tests, applied on top of mono/patch-mono.ps1 (which is
shared with the Stardew app and stays as it is).
Usage: patch_mono_terraria.py <dotnet/runtime checkout at v9.0.22>
Every anchor has to occur exactly once, so a changed upstream file fails loudly.
"""
import os
import sys

root = sys.argv[1]


def edit(path, edits):
    full = os.path.join(root, path)
    with open(full, newline="") as f:
        text = f.read()
    for old, new in edits:
        n = text.count(old)
        if n != 1:
            sys.exit(f"{path}: expected one match, found {n}, for:\n{old}")
        text = text.replace(old, new)
    with open(full, "w", newline="") as f:
        f.write(text)
    print(f"patched {path} ({len(edits)} edits)")


# Bug in Mono on Intel (also in the current upstream main branch): when compiled code goes
# through a trampoline, tramp-amd64.c tags the saved "previous LMF" pointer with 1 + 4
# (4 = "this is a MonoLMFTramp"). The unwinder strips the three low bits, but the interpreter's
# two walks of that list strip only the lowest two, so they continue 4 bytes off and read
# garbage: a crash in the garbage collector as soon as compiled code and the interpreter call
# each other from several threads. The arm64 trampolines don't tag the pointer, so an iPhone
# never sees this; it only broke these tests.
edit("src/mono/mono/mini/interp/interp.c", [
    ("lmf = (MonoLMF*)((gsize)lmf->previous_lmf & ~3);", "lmf = (MonoLMF*)((gsize)lmf->previous_lmf & ~7);"),
    ("lmf = (MonoLMF *)(((gsize) lmf->previous_lmf) & ~3);", "lmf = (MonoLMF *)(((gsize) lmf->previous_lmf) & ~7);"),
])

# Another bug in the unwinder: after each frame it drops the saved "LMF" entry when the stack
# pointer is at or past it ("unused lmf"). An entry exactly AT the stack pointer belongs to the
# function being returned to and is still needed; an entry of the frame just left is always
# below. When the C compiler puts do_jit_call's entry at the very bottom of its stack frame,
# exceptions thrown by precompiled code skip the interpreted methods that called it, catch
# blocks included. That is so in the Intel iPhone simulator build; in the arm64 iPhone build the
# entry happens to sit 0x80 higher.
edit("src/mono/mono/mini/mini-exceptions.c", [
    ("if (*lmf && ((*lmf) != jit_tls->first_lmf) && ((gpointer)MONO_CONTEXT_GET_SP (new_ctx) >= (gpointer)(*lmf))) {",
     "if (*lmf && ((*lmf) != jit_tls->first_lmf) && ((gpointer)MONO_CONTEXT_GET_SP (new_ctx) > (gpointer)(*lmf))) {"),
    ("if (not_i2m && *lmf && ((*lmf) != jit_tls->first_lmf) && ((gpointer)MONO_CONTEXT_GET_SP (new_ctx) >= (gpointer)(*lmf))) {",
     "if (not_i2m && *lmf && ((*lmf) != jit_tls->first_lmf) && ((gpointer)MONO_CONTEXT_GET_SP (new_ctx) > (gpointer)(*lmf))) {"),
])

# Terraria's world generator recurses deeply (WorldGen.nextCount) and overflowed the
# interpreter's 1 MB stack.
edit("src/mono/mono/mini/interp/interp-internals.h", [
    ("#define INTERP_STACK_SIZE (1024*1024)", "#define INTERP_STACK_SIZE (16*1024*1024)"),
])

# A method that mods hook has to run in the interpreter: only there can calls to it be sent
# somewhere else (mono_interp_redirect_method). tmlpatch interp:<list> marks such methods
# NoInlining + NoOptimization; leave methods marked NoOptimization out of precompiled code.
# Precompiled callers then reach them through the runtime, which enters the interpreter.
edit("src/mono/mono/mini/aot-compiler.c", [
    ("""	if (method->iflags & METHOD_IMPL_ATTRIBUTE_INTERNAL_CALL)
		return;

	wrapped = mono_marshal_method_from_wrapper (method);
	if (wrapped &&""", """	if (method->iflags & METHOD_IMPL_ATTRIBUTE_INTERNAL_CALL)
		return;

	/* Terraria tests: see patch_mono_terraria.py. 0x40 = NoOptimization */
	if (acfg->aot_opts.interp && method->wrapper_type == MONO_WRAPPER_NONE && (method->iflags & 0x40)) {
		printf ("Left to the interpreter: %s\\n", mono_method_get_full_name (method));
		return;
	}

	wrapped = mono_marshal_method_from_wrapper (method);
	if (wrapped &&"""),
])

# Precompiled code for mods. tModLoader loads mods from memory, so there is no file name to find
# their precompiled code by. In an iPhone app, code linked into the app is found by assembly name
# (mono_aot_register_module); do the same here, in the folder TERRARIA_AOT_MODS.
edit("src/mono/mono/mini/aot-runtime.c", [
    ("""		g_free (aot_name);
		if (!sofile) {
			GList *l;
""", """		g_free (aot_name);
		char *mods_dir = g_getenv ("TERRARIA_AOT_MODS");
		if (!sofile && mods_dir) {
			ERROR_DECL (mod_error);
			aot_name = g_strdup_printf ("%s/%s.dll%s", mods_dir, assembly->aname.name, MONO_SOLIB_EXT);
			sofile = mono_dl_open (aot_name, MONO_DL_LAZY, mod_error);
			if (sofile) {
				found_aot_name = g_strdup (aot_name);
				printf ("[terraria] precompiled code for %s\\n", assembly->aname.name);
			}
			mono_error_cleanup (mod_error);
			g_free (aot_name);
		}
		g_free (mods_dir);
		if (!sofile) {
			GList *l;
"""),
])

# The start code of a class whose static fields have start values (static int[] A = {...}) may run
# any time before the first use of such a field. .NET runs it right at the first use. Precompiled
# code runs it as soon as a method that mentions the field is called for the first time, whether it
# gets that far or not. Mods count on .NET's way: Calamity's list of plants asks tModLoader for the
# numbers of its own tiles, got 0 for all of them because they didn't exist yet, and 0 is dirt, so
# dirt was treated like a plant and drawn wrong. With TERRARIA_LAZY_STATICS set, mono-aot-cross
# puts the check in front of every use, as it does for classes with a static constructor, and at
# run time the classes of mods (anything outside the default load context) no longer start early:
# not when code that mentions their fields is loaded, not when an object is made or a method called.
edit("src/mono/mono/mini/method-to-ir.c", [
    ("""	if (mono_class_is_before_field_init (klass)) {
		if (cfg->method == method)
			return FALSE;
	}

	if (!mono_class_needs_cctor_run (klass, method))
		return FALSE;
""", """	if (cfg->compile_aot && mono_class_is_before_field_init (klass) && g_hasenv ("TERRARIA_LAZY_STATICS"))
		return mono_class_needs_cctor_run (klass, method);

	if (mono_class_is_before_field_init (klass)) {
		if (cfg->method == method)
			return FALSE;
	}

	if (!mono_class_needs_cctor_run (klass, method))
		return FALSE;
"""),
    # Fields that exist once per thread are read without that check.
    ("""				int idx, static_data_reg, array_reg, dreg;

""", """				int idx, static_data_reg, array_reg, dreg;

				if (cfg->compile_aot && !context_used && mono_class_is_before_field_init (klass) && g_hasenv ("TERRARIA_LAZY_STATICS") && mono_class_needs_cctor_run (klass, method))
					emit_class_init (cfg, klass, TRUE);

"""),
])
edit("src/mono/mono/mini/mini-runtime.h", [
    ("""typedef void (*MonoRuntimeInitCallback) (void);
""", """gboolean mini_class_starts_late (MonoClass *klass);

typedef void (*MonoRuntimeInitCallback) (void);
"""),
])
edit("src/mono/mono/mini/mini-runtime.c", [
    ("""static guint32 default_opt = 0;
""", """/* A mod's class whose static fields have start values: only using such a field starts it. */
gboolean
mini_class_starts_late (MonoClass *klass)
{
	return mono_class_is_before_field_init (klass) && mono_image_get_alc (m_class_get_image (klass)) != mono_alc_get_default ();
}

static guint32 default_opt = 0;
"""),
    ("""		g_assert (vtable);
		if (!mono_runtime_class_init_full (vtable, error))
			return NULL;

		code = MINI_ADDR_TO_FTNPTR (info->code_start);
""", """		g_assert (vtable);
		if (!mini_class_starts_late (method->klass) && !mono_runtime_class_init_full (vtable, error))
			return NULL;

		code = MINI_ADDR_TO_FTNPTR (info->code_start);
"""),
    ("""				mono_error_assert_ok (error);
				if (!mono_runtime_class_init_full (vtable, error))
					return NULL;
""", """				mono_error_assert_ok (error);
				if (!mini_class_starts_late (method->klass) && !mono_runtime_class_init_full (vtable, error))
					return NULL;
"""),
    ("""	if (!mono_runtime_class_init_full (info->vtable, error)) {
""", """	if (!mini_class_starts_late (info->vtable->klass) && !mono_runtime_class_init_full (info->vtable, error)) {
"""),
    ("""		if (!vtable->initialized && !mono_class_is_before_field_init (vtable->klass) && (!method || mono_class_needs_cctor_run (vtable->klass, method)))
""", """		if (!vtable->initialized && (!mono_class_is_before_field_init (vtable->klass) || mini_class_starts_late (vtable->klass)) && (!method || mono_class_needs_cctor_run (vtable->klass, method)))
"""),
])
edit("src/mono/mono/mini/aot-runtime.c", [
    ("""	} else if (from_plt && klass_to_run_ctor && !mono_class_is_gtd (klass_to_run_ctor)) {
""", """	} else if (from_plt && klass_to_run_ctor && !mono_class_is_gtd (klass_to_run_ctor) && !mini_class_starts_late (klass_to_run_ctor)) {
"""),
])
edit("src/mono/mono/mini/interp/interp.c", [
    ("""			if (!is_ok (error) || !mono_runtime_class_init_full (vtable, error)) {
				MonoException *exc = interp_error_convert_to_exception (frame, error, ip);
""", """			if (!is_ok (error) || (!mini_class_starts_late (newobj_class) && !mono_runtime_class_init_full (vtable, error))) {
				MonoException *exc = interp_error_convert_to_exception (frame, error, ip);
"""),
])
edit("src/mono/mono/mini/interp/transform.c", [
    ("""	if (!method_class_vt->initialized) {
		mono_runtime_class_init_full (method_class_vt, error);
""", """	if (!method_class_vt->initialized && !mini_class_starts_late (imethod->method->klass)) {
		mono_runtime_class_init_full (method_class_vt, error);
"""),
    ("""	push_simple_type (td, STACK_TYPE_MP);
	if (mono_class_field_is_special_static (field)) {
		guint32 offset = GPOINTER_TO_UINT (mono_special_static_field_get_offset (field, error));
""", """	push_simple_type (td, STACK_TYPE_MP);
	if (mono_class_field_is_special_static (field)) {
		mono_runtime_class_init_full (vtable, error);
		return_if_nok (error);
		guint32 offset = GPOINTER_TO_UINT (mono_special_static_field_get_offset (field, error));
"""),
    ("""	if (mono_class_field_is_special_static (field)) {
		guint32 offset = GPOINTER_TO_UINT (mono_special_static_field_get_offset (field, error));
		mono_error_assert_ok (error);
		g_assert (offset && (offset & 0x80000000) == 0);
""", """	if (mono_class_field_is_special_static (field)) {
		mono_runtime_class_init_full (vtable, error);
		return_if_nok (error);
		guint32 offset = GPOINTER_TO_UINT (mono_special_static_field_get_offset (field, error));
		mono_error_assert_ok (error);
		g_assert (offset && (offset & 0x80000000) == 0);
"""),
])

# Which processor cores a thread gets on an iPhone is decided by its "quality of service". Mono sets
# a thread's priority the old way, which takes that away for good. The game does it to its own main
# thread: ReLogic.Threading.FastParallel, which works out the light, raises and restores its
# priority each time. From then on iOS no longer knew that this is the thread everybody waits for,
# and could run it on the slow cores. So: the main thread keeps what iOS gave it, other threads
# get a quality that fits their priority.
edit("src/mono/mono/metadata/threads.c", [
    ("""#else /* !HOST_WIN32 and not HOST_FUCHSIA */
""", """#elif defined(HOST_DARWIN)
	extern int pthread_main_np (void);      /* the header hides it with _XOPEN_SOURCE */
	if (pthread_main_np () || !pthread_equal (thread_get_tid (internal), pthread_self ()))
		return;
	pthread_set_qos_class_self_np (priority > MONO_THREAD_PRIORITY_NORMAL ? QOS_CLASS_USER_INTERACTIVE :
		priority == MONO_THREAD_PRIORITY_NORMAL ? QOS_CLASS_USER_INITIATED :
		priority == MONO_THREAD_PRIORITY_BELOW_NORMAL ? QOS_CLASS_DEFAULT : QOS_CLASS_UTILITY, 0);
#else /* !HOST_WIN32 and not HOST_FUCHSIA */
"""),
])

# Building small methods into the ones that call them. Mono only does that up to a size of 20
# (MONO_INLINELIMIT changes it) and a "cost" of 60, so reading an item of a list or a property of a
# block of the world was a call each time, and the game does little else. MONO_INLINECOST changes
# the second number.
edit("src/mono/mono/mini/method-to-ir.c", [
    ("""	if ((costs >= 0 && costs < 60) || inline_always ||""", """	static int cost_limit;
	if (!cost_limit) {
		char *cost = g_getenv ("MONO_INLINECOST");
		cost_limit = cost ? atoi (cost) : 60;
		g_free (cost);
	}
	if ((costs >= 0 && costs < cost_limit) || inline_always ||"""),
])

# ---- JIT mode ------------------------------------------------------------------------------------
# With StikDebug attached at the start, an iPhone lets the app make code while it runs
# (terraria/app/native/jit.m), into one region that patch-mono.ps1 taught Mono to use. The Stardew
# app then compiles everything that way. Terraria with Calamity has several times as much code, so
# here the precompiled code stays in use and the JIT does what the interpreter does otherwise
# ("hybrid" in Mono, --hybrid-aot on the command line).

# Mono takes code compiled with "full" only when it can't compile anything itself. The hybrid mode
# is made for code compiled with "hybrid", which differs from "full" in nothing but this mark.
edit("src/mono/mono/mini/aot-runtime.c", [
    ("""	if (!mono_aot_only && full_aot) {
""", """	if (!mono_aot_only && full_aot && mono_aot_mode != MONO_AOT_MODE_HYBRID) {
"""),
])

edit("src/mono/mono/mini/method-to-ir.c", [
    # The Stardew app builds none of the game's methods into others, because any of them may be
    # hooked. Here those that mods hook are marked NoInlining beforehand (tmlpatch interp:).
    # Not so what MonoMod makes while the game runs: each of its hooks goes through a tiny method
    # that only says "should've been detoured!" until it is.
    ("""		gboolean allow_inline = FALSE;
""", """		gboolean allow_inline = TRUE;
		if (method->dynamic || method->wrapper_type == MONO_WRAPPER_DYNAMIC_METHOD)
			return FALSE;
"""),
    # NoOptimization only means "not in the precompiled code" here (see above).
    ("""		cfg->disable_inline = (method->iflags & METHOD_IMPL_ATTRIBUTE_NOOPTIMIZATION) || is_jit_optimizer_disabled (method);
""", """		cfg->disable_inline = (cfg->compile_aot && (method->iflags & METHOD_IMPL_ATTRIBUTE_NOOPTIMIZATION)) || is_jit_optimizer_disabled (method);
"""),
    # Mods' classes start at the first use of a static field with the JIT, too (see "The start code
    # of a class" above), neither when a method that mentions the field is compiled nor before one
    # of the class's methods is built into another.
    ("""	if (cfg->compile_aot && mono_class_is_before_field_init (klass) && g_hasenv ("TERRARIA_LAZY_STATICS"))
		return mono_class_needs_cctor_run (klass, method);
""", """	if (cfg->compile_aot && mono_class_is_before_field_init (klass) && g_hasenv ("TERRARIA_LAZY_STATICS"))
		return mono_class_needs_cctor_run (klass, method);

	if (!cfg->compile_aot && mini_class_starts_late (klass))
		return mono_class_needs_cctor_run (klass, method);
"""),
    ("""				if (cfg->compile_aot && !context_used && mono_class_is_before_field_init (klass) && g_hasenv ("TERRARIA_LAZY_STATICS") && mono_class_needs_cctor_run (klass, method))
""", """				if (!context_used && mono_class_needs_cctor_run (klass, method) &&
					(cfg->compile_aot ? mono_class_is_before_field_init (klass) && g_hasenv ("TERRARIA_LAZY_STATICS") : mini_class_starts_late (klass)))
"""),
    ("""				if (!cfg->compile_aot) {
					if (!mono_runtime_class_init_full (vtable, error)) {
						mono_error_cleanup (error);
						return FALSE;
""", """				if (!cfg->compile_aot) {
					if (!m_class_get_runtime_vtable (method->klass) || (mini_class_starts_late (method->klass) && !vtable->initialized))
						return FALSE;
					if (!mono_runtime_class_init_full (vtable, error)) {
						mono_error_cleanup (error);
						return FALSE;
"""),
])

# Two more places where only the JIT starts a class: right after it has compiled any method of it, and
# before an object of it is made. The first one brought the lines in the dirt back on the iPhone: whichever
# of a class's methods has no precompiled code there started it, long before the mod had its blocks.
edit("src/mono/mono/mini/mini.c", [
    ("""	if (!mono_runtime_class_init_full (vtable, error))
		return NULL;
	return MINI_ADDR_TO_FTNPTR (code);
""", """	if (!mini_class_starts_late (method->klass) && !mono_runtime_class_init_full (vtable, error))
		return NULL;
	return MINI_ADDR_TO_FTNPTR (code);
"""),
])
edit("src/mono/mono/mini/method-to-ir.c", [
    ("""					if (mini_field_access_needs_cctor_run (cfg, method, cmethod->klass, vtable) && !(g_slist_find (class_inits, cmethod->klass))) {
""", """					if ((cfg->compile_aot || !mini_class_starts_late (cmethod->klass)) &&
						mini_field_access_needs_cctor_run (cfg, method, cmethod->klass, vtable) && !(g_slist_find (class_inits, cmethod->klass))) {
"""),
])

# Precompiled code is part of the signed app and can't be changed, so a method that has some can't
# be hooked with the JIT either. Say so instead of crashing.
edit("src/mono/mono/mini/interp/interp.c", [
    ("""	guint8 *from_addr = (guint8 *)MINI_FTNPTR_TO_ADDR (from_code);
""", """	guint8 *from_addr = (guint8 *)MINI_FTNPTR_TO_ADDR (from_code);
	MonoJitInfo *from_ji = mono_jit_info_table_find_internal (from_addr, TRUE, FALSE);
	if (from_ji && from_ji->from_aot)
		return -1;
"""),
])

# For the tests on ARM Linux: TERRARIA_TEST_DUALMAP=<MB> gives Mono a region like the iPhone's, one
# view of it that runs but can't be written and one that can be written but doesn't run.
edit("src/mono/mono/utils/mono-codeman.c", [
    ("""#if defined(__APPLE__)
#include <stdio.h>
#include <mach/mach.h>
#include <sys/mman.h>
#endif
""", """#if defined(__APPLE__)
#include <stdio.h>
#include <mach/mach.h>
#include <sys/mman.h>
#elif defined(__linux__)
#include <stdio.h>
#include <stdlib.h>
#include <sys/mman.h>
#include <sys/syscall.h>
#include <unistd.h>
#endif
"""),
    ("""#if defined(__APPLE__) && defined(__aarch64__)
	if (!no_exec && !sv_jit_rx_base) {
""", """#if defined(__linux__) && defined(__aarch64__)
	const char *test_size = no_exec || sv_jit_rx_base ? NULL : getenv ("TERRARIA_TEST_DUALMAP");
	if (test_size) {
		gsize size = (gsize)atoi (test_size) << 20;
		int fd = (int)syscall (SYS_memfd_create, "jit", 0);
		void *rx = MAP_FAILED, *rw = MAP_FAILED;
		if (fd >= 0 && !ftruncate (fd, (off_t)size)) {
			rx = mmap (NULL, size, PROT_READ | PROT_EXEC, MAP_SHARED, fd, 0);
			rw = mmap (NULL, size, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
		}
		if (rx == MAP_FAILED || rw == MAP_FAILED) {
			fprintf (stderr, "[terraria] no region for the JIT\\n");
			abort ();
		}
		close (fd);
		mono_sv_set_jit_arena (rx, rw, size);
		fprintf (stderr, "[terraria] JIT region of %s MB, runs at %p, written at %p\\n", test_size, rx, rw);
	}
#endif
#if defined(__APPLE__) && defined(__aarch64__)
	if (!no_exec && !sv_jit_rx_base) {
"""),
])
