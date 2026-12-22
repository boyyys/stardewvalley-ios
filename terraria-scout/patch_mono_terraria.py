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
