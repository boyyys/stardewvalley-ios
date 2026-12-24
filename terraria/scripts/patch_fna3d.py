#!/usr/bin/env python3
"""Makes FNA3D use far less memory for pictures (OpenGL ES only), in two ways.

1. Half size.

Terraria's art, and most mods', is drawn at double size: every "pixel" is a 2 x 2 block of
identical pixels. A picture like that looks the same when it is stored at half size and shown with
nearest-pixel sampling, and takes a quarter of the memory. With Calamity the pictures alone take
more than 2 GB otherwise, and iOS closes an app at about 3.5 GB.

So a plain RGBA picture gets no memory until its pixels arrive; if all its 2 x 2 blocks are even in
colour, only one pixel of each is stored. To the game nothing changes: sizes stay the same, and
pixels read back are doubled again. A later change to part of a picture gives it its full size.

2. Packed until needed. The game loads thousands of pictures when it starts (whole alphabets of
   letters, every item, enemy and background of Calamity) and most are never drawn in a session.
   A picture's pixels are kept compressed (LZ4, about a tenth of the size) and only go to the
   graphics chip when the picture is drawn for the first time. After two minutes without being drawn
   they leave it again. A picture that the game changes later is left alone after that.
   FNA3D_PICTURE_IDLE sets the number of frames for the tests.

Usage: patch_fna3d.py <FNA3D 23.10 source folder> <LZ4 source folder>. Every anchor has to occur
exactly once."""
import sys

path = sys.argv[1] + "/src/FNA3D_Driver_OpenGL.c"
text = open(path).read()
make = open(sys.argv[1] + "/CMakeLists.txt").read()
if make.count("src/FNA3D_Driver_OpenGL.c\n") != 1:
    sys.exit("CMakeLists.txt has changed")
open(sys.argv[1] + "/CMakeLists.txt", "w").write(make.replace("src/FNA3D_Driver_OpenGL.c\n", "src/FNA3D_Driver_OpenGL.c\n\tsrc/lz4.c\n"))
for name in ("lz4.c", "lz4.h"):
    with open(f"{sys.argv[1]}/src/{name}", "w") as f:
        f.write(open(f"{sys.argv[2]}/lib/{name}").read())


def edit(old, new):
    global text
    if text.count(old) != 1:
        sys.exit(f"{path}: expected one match, found {text.count(old)}, for:\n{old}")
    text = text.replace(old, new)


edit("""	OpenGLTexture *next; /* linked list */
""", """	OpenGLTexture *next; /* linked list */
	/* See patch_fna3d.py. 0 = as asked, 1 = no pixels yet, 2 = half size, 3 = only in packed */
	uint8_t storage;
	uint8_t packedHalf; /* the packed pixels are those of the half size */
	uint8_t *packed; /* the pixels, compressed, or NULL */
	int32_t packedSize;
	uint32_t packedIndex; /* place in packList */
	uint32_t lastUsed; /* frame */
""")
edit("""#include "FNA3D_Driver_OpenGL.h"
""", """#include "FNA3D_Driver_OpenGL.h"
#include "lz4.h"
""")
edit("""	/* Only the faux-backbuffer supports presenting
""", """	PACK_Sweep(renderer);

	/* Only the faux-backbuffer supports presenting
""")
edit("""static void OPENGL_SwapBuffers(
""", """void FNA3D_PictureIdle(int32_t frames);
static uint32_t packFrame, packCount, packRoom, packAwake;
static int32_t packIdle = -1;
static uint64_t packBytes, packAwakeBytes, packLogged;
static OpenGLTexture **packList;
static void PACK_Sweep(OpenGLRenderer *renderer);
static void PACK_Wake(OpenGLRenderer *renderer, OpenGLTexture *tex);
static void PACK_Drop(OpenGLTexture *tex);

static void OPENGL_SwapBuffers(
""")
edit("""static void OPENGL_VerifySampler(
	FNA3D_Renderer *driverData,
	int32_t index,
	FNA3D_Texture *texture,
	FNA3D_SamplerState *sampler
) {
""", """static void HALF_Undo(OpenGLRenderer *renderer, OpenGLTexture *tex);

static void OPENGL_VerifySampler(
	FNA3D_Renderer *driverData,
	int32_t index,
	FNA3D_Texture *texture,
	FNA3D_SamplerState *sampler
) {
	FNA3D_SamplerState nearest;
""")
edit("""	result->external = 1;
""", """	result->external = 1;
	result->storage = 0;
	result->packed = NULL;
""")
edit("""	result->external = 0;

	BindTexture(renderer, result);
""", """	result->external = 0;
	result->storage = 0;
	result->packed = NULL;
	result->lastUsed = packFrame;

	BindTexture(renderer, result);
""")
edit("""static FNA3D_Texture* OPENGL_CreateTexture2D(
	FNA3D_Renderer *driverData,
	FNA3D_SurfaceFormat format,
	int32_t width,
""", """static uint8_t OPENGL_INTERNAL_ReadTargetIfApplicable(
	FNA3D_Renderer *driverData,
	FNA3D_Texture* textureIn,
	int32_t level,
	void* data,
	int32_t subX,
	int32_t subY,
	int32_t subW,
	int32_t subH
);

static uint32_t halfCount, halfOther;
static uint64_t halfSaved;

/* The picture with one pixel for each 2 x 2 block, or NULL if any block has different pixels. */
static uint32_t* HALF_Shrink(const uint32_t *data, int32_t w, int32_t h)
{
	int32_t x, y;
	uint32_t *result, *out;

	if ((w & 1) || (h & 1))
	{
		return NULL;
	}
	for (y = 0; y < h; y += 2)
	{
		const uint32_t *row = data + (size_t) y * w;
		if (SDL_memcmp(row, row + w, (size_t) w * 4) != 0)
		{
			return NULL;
		}
		for (x = 0; x < w; x += 2)
		{
			if (row[x] != row[x + 1])
			{
				return NULL;
			}
		}
	}
	result = out = (uint32_t*) SDL_malloc((size_t) (w / 2) * (h / 2) * 4);
	if (result == NULL)
	{
		return NULL;
	}
	for (y = 0; y < h; y += 2)
	{
		const uint32_t *row = data + (size_t) y * w;
		for (x = 0; x < w; x += 2)
		{
			*out++ = row[x];
		}
	}
	return result;
}

static void HALF_Store(OpenGLRenderer *renderer, OpenGLTexture *tex, int32_t w, int32_t h, const void *data)
{
	BindTexture(renderer, tex);
	renderer->glTexImage2D(
		GL_TEXTURE_2D, 0, XNAToGL_TextureInternalFormat[tex->format], w, h, 0,
		XNAToGL_TextureFormat[tex->format], XNAToGL_TextureDataType[tex->format], data
	);
}

/* Reads a part of a half size picture, doubled again. */
static void HALF_Read(OpenGLRenderer *renderer, OpenGLTexture *tex, int32_t x, int32_t y, int32_t w, int32_t h, uint32_t *data)
{
	int32_t i, j, hw = tex->twod.width / 2, hh = tex->twod.height / 2;
	uint32_t *half = (uint32_t*) SDL_malloc((size_t) hw * hh * 4);
	OPENGL_INTERNAL_ReadTargetIfApplicable(
		(FNA3D_Renderer*) renderer, (FNA3D_Texture*) tex, 0, half, 0, 0, hw, hh
	);
	for (j = 0; j < h; j += 1)
	{
		for (i = 0; i < w; i += 1)
		{
			data[(size_t) j * w + i] = half[(size_t) ((y + j) / 2) * hw + (x + i) / 2];
		}
	}
	SDL_free(half);
}

/* Bytes of the pixels, unpacked, as they go to the graphics chip. */
static int32_t PACK_Size(OpenGLTexture *tex)
{
	int32_t part = tex->packedHalf ? 2 : 1;
	return (tex->twod.width / part) * (tex->twod.height / part) * 4;
}

/* Forgets the packed pixels. The picture can't be put away any more then. */
static void PACK_Drop(OpenGLTexture *tex)
{
	if (tex->packed == NULL)
	{
		return;
	}
	if (tex->storage != 3)
	{
		packAwake -= 1;
		packAwakeBytes -= PACK_Size(tex);
	}
	packBytes -= tex->packedSize;
	SDL_free(tex->packed);
	tex->packed = NULL;
	packCount -= 1;
	packList[tex->packedIndex] = packList[packCount];
	packList[tex->packedIndex]->packedIndex = tex->packedIndex;
}

/* Keeps the pixels, compressed, instead of giving them to the graphics chip. */
static uint8_t PACK_Keep(OpenGLTexture *tex, const void *data, int32_t w, int32_t h, uint8_t half)
{
	int32_t size = w * h * 4, bound = LZ4_compressBound(size);
	char *buffer;

	if (packCount == packRoom)
	{
		OpenGLTexture **more = (OpenGLTexture**) SDL_realloc(packList, sizeof(OpenGLTexture*) * (packRoom + 4096));
		if (more == NULL)
		{
			return 0;
		}
		packList = more;
		packRoom += 4096;
	}
	if (bound <= 0 || (buffer = (char*) SDL_malloc(bound)) == NULL)
	{
		return 0;
	}
	tex->packedSize = LZ4_compress_default((const char*) data, buffer, size, bound);
	tex->packed = tex->packedSize > 0 ? (uint8_t*) SDL_malloc(tex->packedSize) : NULL;
	if (tex->packed != NULL)
	{
		SDL_memcpy(tex->packed, buffer, tex->packedSize);
		tex->packedHalf = half;
		tex->storage = 3;
		tex->packedIndex = packCount;
		packList[packCount] = tex;
		packCount += 1;
		packBytes += tex->packedSize;
	}
	SDL_free(buffer);
	return tex->packed != NULL;
}

/* The unpacked pixels, to be freed by the caller. */
static uint32_t* PACK_Pixels(OpenGLTexture *tex)
{
	int32_t size = PACK_Size(tex);
	uint32_t *data = (uint32_t*) SDL_malloc(size);
	if (data != NULL && LZ4_decompress_safe((const char*) tex->packed, (char*) data, tex->packedSize, size) != size)
	{
		FNA3D_LogError("A packed picture is damaged!");
	}
	return data;
}

/* Gives the pixels to the graphics chip. Binds the picture to the first slot. */
static void PACK_Wake(OpenGLRenderer *renderer, OpenGLTexture *tex)
{
	int32_t part = tex->packedHalf ? 2 : 1;
	uint32_t *data = PACK_Pixels(tex);
	HALF_Store(renderer, tex, tex->twod.width / part, tex->twod.height / part, data);
	SDL_free(data);
	tex->storage = tex->packedHalf ? 2 : 0;
	tex->lastUsed = packFrame;
	packAwake += 1;
	packAwakeBytes += PACK_Size(tex);
	if (tex->packedSize > PACK_Size(tex) / 2)
	{
		/* Hardly smaller than the pixels: not worth keeping both. */
		PACK_Drop(tex);
	}
}

/* Reads a part of a picture that is only there packed. */
static void PACK_Read(OpenGLTexture *tex, int32_t x, int32_t y, int32_t w, int32_t h, uint32_t *data)
{
	int32_t i, j, part = tex->packedHalf ? 2 : 1, stride = tex->twod.width / part;
	uint32_t *pixels = PACK_Pixels(tex);
	for (j = 0; j < h; j += 1)
	{
		for (i = 0; i < w; i += 1)
		{
			data[(size_t) j * w + i] = pixels[(size_t) ((y + j) / part) * stride + (x + i) / part];
		}
	}
	SDL_free(pixels);
}

/* For the app: after how many frames without being drawn a picture is put away. */
void FNA3D_PictureIdle(int32_t frames)
{
	packIdle = frames;
}

/* Called once per frame: now and then takes the pixels of pictures that weren't drawn for a while
 * off the graphics chip. */
static void PACK_Sweep(OpenGLRenderer *renderer)
{
	uint32_t i, away = 0;
	int32_t s;
	uint64_t change;
	OpenGLTexture *bound = renderer->textures[0];

	if (packIdle < 0)
	{
		const char *idle = SDL_getenv("FNA3D_PICTURE_IDLE");
		packIdle = idle != NULL ? SDL_atoi(idle) : 7200;
	}
	packFrame += 1;
	if (packFrame % (packIdle < 300 ? 30 : 300) != 0)
	{
		return;
	}
	for (i = 0; i < packCount && away < 200; i += 1)
	{
		OpenGLTexture *tex = packList[i];
		if (tex->storage == 3 || packFrame - tex->lastUsed <= (uint32_t) packIdle)
		{
			continue;
		}
		for (s = 0; s < renderer->numTextureSlots + renderer->numVertexTextureSlots; s += 1)
		{
			if (renderer->textures[s] == tex || tex == bound)
			{
				break;
			}
		}
		if (s < renderer->numTextureSlots + renderer->numVertexTextureSlots)
		{
			continue;
		}
		HALF_Store(renderer, tex, 1, 1, NULL);
		tex->storage = 3;
		packAwake -= 1;
		packAwakeBytes -= PACK_Size(tex);
		away += 1;
	}
	if (away > 0)
	{
		BindTexture(renderer, bound);
	}
	change = packBytes + packAwakeBytes;
	change = change > packLogged ? change - packLogged : packLogged - change;
	if (change > (20 << 20))
	{
		packLogged = packBytes + packAwakeBytes;
		FNA3D_LogInfo(
			"Pictures: %u packed in %u MB; %u of them in use, %u MB",
			packCount, (uint32_t) (packBytes >> 20), packAwake, (uint32_t) (packAwakeBytes >> 20)
		);
	}
}

/* Gives the picture its full size after all. */
static void HALF_Undo(OpenGLRenderer *renderer, OpenGLTexture *tex)
{
	uint32_t *full = NULL;
	int32_t w = tex->twod.width, h = tex->twod.height;
	if (tex->storage == 3)
	{
		PACK_Wake(renderer, tex);
	}
	PACK_Drop(tex);
	if (tex->storage == 0)
	{
		return;
	}
	if (tex->storage == 2)
	{
		full = (uint32_t*) SDL_malloc((size_t) w * h * 4);
		HALF_Read(renderer, tex, 0, 0, w, h, full);
		halfSaved -= (uint64_t) w * h * 3;
	}
	HALF_Store(renderer, tex, w, h, full);
	SDL_free(full);
	tex->storage = 0;
}

static FNA3D_Texture* OPENGL_CreateTexture2D(
	FNA3D_Renderer *driverData,
	FNA3D_SurfaceFormat format,
	int32_t width,
""")
edit("""	result->twod.width = width;
	result->twod.height = height;

	glFormat = XNAToGL_TextureFormat[format];
	glInternalFormat = XNAToGL_TextureInternalFormat[format];
	if (glFormat == GL_COMPRESSED_TEXTURE_FORMATS)
	{
		for (i = 0; i < levelCount; i += 1)
""", """	result->twod.width = width;
	result->twod.height = height;

	if (renderer->useES3 && format == FNA3D_SURFACEFORMAT_COLOR && levelCount == 1 && !isRenderTarget)
	{
		result->storage = 1;
		return (FNA3D_Texture*) result;
	}

	glFormat = XNAToGL_TextureFormat[format];
	glInternalFormat = XNAToGL_TextureInternalFormat[format];
	if (glFormat == GL_COMPRESSED_TEXTURE_FORMATS)
	{
		for (i = 0; i < levelCount; i += 1)
""")
edit("""		cmd.setTextureData2D.dataLength = dataLength;
		ForceToMainThread(renderer, &cmd);
		return;
	}
""", """		cmd.setTextureData2D.dataLength = dataLength;
		ForceToMainThread(renderer, &cmd);
		return;
	}

	if (glTexture->storage != 0 || glTexture->packed != NULL)
	{
		if (	level == 0 && x == 0 && y == 0 &&
			w == glTexture->twod.width && h == glTexture->twod.height	)
		{
			uint32_t *half = HALF_Shrink((const uint32_t*) data, w, h);
			uint8_t first = glTexture->storage == 1;
			int32_t part = half != NULL ? 2 : 1;
			const void *pixels = half != NULL ? (const void*) half : data;
			if (glTexture->storage == 2 || (glTexture->storage == 3 && glTexture->packedHalf))
			{
				halfSaved -= (uint64_t) w * h * 3;
			}
			PACK_Drop(glTexture);
			if (!first || !PACK_Keep(glTexture, pixels, w / part, h / part, half != NULL))
			{
				HALF_Store(renderer, glTexture, w / part, h / part, pixels);
				glTexture->storage = half != NULL ? 2 : 0;
			}
			if (half != NULL)
			{
				SDL_free(half);
				halfSaved += (uint64_t) w * h * 3;
				halfCount += 1;
			}
			else
			{
				halfOther += 1;
			}
			if ((halfCount + halfOther) % 1000 == 0)
			{
				FNA3D_LogInfo(
					"Pictures kept at half size: %u of %u, %u MB saved",
					halfCount, halfCount + halfOther, (uint32_t) (halfSaved >> 20)
				);
			}
			return;
		}
		HALF_Undo(renderer, glTexture);
	}
""")
edit("""		cmd.getTextureData2D.dataLength = dataLength;
		ForceToMainThread(renderer, &cmd);
		return;
	}
""", """		cmd.getTextureData2D.dataLength = dataLength;
		ForceToMainThread(renderer, &cmd);
		return;
	}

	if (((OpenGLTexture*) texture)->storage == 1)
	{
		HALF_Undo(renderer, (OpenGLTexture*) texture);
	}
	else if (((OpenGLTexture*) texture)->storage == 3)
	{
		PACK_Read((OpenGLTexture*) texture, x, y, w, h, (uint32_t*) data);
		return;
	}
	else if (((OpenGLTexture*) texture)->storage == 2)
	{
		HALF_Read(renderer, (OpenGLTexture*) texture, x, y, w, h, (uint32_t*) data);
		return;
	}
""")
edit("""			renderer->textures[index] = &NullTexture;
		}
		return;
	}

	if (	tex == renderer->textures[index] &&
		sampler->addressU == tex->wrapS &&
""", """			renderer->textures[index] = &NullTexture;
		}
		return;
	}

	tex->lastUsed = packFrame;
	if (tex->storage == 1 || tex->storage == 3)
	{
		/* Uses the first slot, where another picture may be waiting to be drawn. */
		OpenGLTexture *bound = renderer->textures[0];
		if (tex->storage == 1)
		{
			HALF_Undo(renderer, tex);
		}
		else
		{
			PACK_Wake(renderer, tex);
		}
		BindTexture(renderer, bound);
	}
	if (tex->storage == 2 && sampler->filter != FNA3D_TEXTUREFILTER_POINT)
	{
		/* Blending neighbours would blur what isn't blurred at full size. */
		nearest = *sampler;
		nearest.filter = FNA3D_TEXTUREFILTER_POINT;
		sampler = &nearest;
	}

	if (	tex == renderer->textures[index] &&
		sampler->addressU == tex->wrapS &&
""")
edit("""	if (!texture->external)
	{
		renderer->glDeleteTextures(1, &texture->handle);
	}
	SDL_free(texture);
""", """	if (texture->storage == 2 || (texture->storage == 3 && texture->packedHalf))
	{
		halfSaved -= (uint64_t) texture->twod.width * texture->twod.height * 3;
	}
	PACK_Drop(texture);
	if (!texture->external)
	{
		renderer->glDeleteTextures(1, &texture->handle);
	}
	SDL_free(texture);
""")
open(path, "w").write(text)
print("patched " + path)
