#!/usr/bin/env python3
"""Makes FNA3D keep pixel art at half size in memory (OpenGL ES only).

Terraria's art, and most mods', is drawn at double size: every "pixel" is a 2 x 2 block of
identical pixels. A picture like that looks the same when it is stored at half size and shown with
nearest-pixel sampling, and takes a quarter of the memory. With Calamity the pictures alone take
more than 2 GB otherwise, and iOS closes an app at about 3.5 GB.

So a plain RGBA picture gets no memory until its pixels arrive; if all its 2 x 2 blocks are even in
colour, only one pixel of each is stored. To the game nothing changes: sizes stay the same, and
pixels read back are doubled again. A later change to part of a picture gives it its full size.

Usage: patch_fna3d.py <FNA3D 23.10 source folder>. Every anchor has to occur exactly once."""
import sys

path = sys.argv[1] + "/src/FNA3D_Driver_OpenGL.c"
text = open(path).read()


def edit(old, new):
    global text
    if text.count(old) != 1:
        sys.exit(f"{path}: expected one match, found {text.count(old)}, for:\n{old}")
    text = text.replace(old, new)


edit("""	OpenGLTexture *next; /* linked list */
""", """	OpenGLTexture *next; /* linked list */
	uint8_t storage; /* 0 = as asked, 1 = no pixels yet, 2 = half size, see patch_fna3d.py */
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
""")
edit("""	result->external = 0;

	BindTexture(renderer, result);
""", """	result->external = 0;
	result->storage = 0;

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

/* Gives the picture its full size after all. */
static void HALF_Undo(OpenGLRenderer *renderer, OpenGLTexture *tex)
{
	uint32_t *full = NULL;
	int32_t w = tex->twod.width, h = tex->twod.height;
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

	if (glTexture->storage != 0)
	{
		if (	level == 0 && x == 0 && y == 0 &&
			w == glTexture->twod.width && h == glTexture->twod.height	)
		{
			uint32_t *half = HALF_Shrink((const uint32_t*) data, w, h);
			if (glTexture->storage == 2)
			{
				halfSaved -= (uint64_t) w * h * 3;
			}
			if (half != NULL)
			{
				HALF_Store(renderer, glTexture, w / 2, h / 2, half);
				SDL_free(half);
				glTexture->storage = 2;
				halfSaved += (uint64_t) w * h * 3;
				halfCount += 1;
			}
			else
			{
				HALF_Store(renderer, glTexture, w, h, data);
				glTexture->storage = 0;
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

	if (tex->storage == 1)
	{
		HALF_Undo(renderer, tex);
	}
	else if (tex->storage == 2 && sampler->filter != FNA3D_TEXTUREFILTER_POINT)
	{
		/* Blending neighbours would blur what isn't blurred at full size. */
		nearest = *sampler;
		nearest.filter = FNA3D_TEXTUREFILTER_POINT;
		sampler = &nearest;
	}

	if (	tex == renderer->textures[index] &&
		sampler->addressU == tex->wrapS &&
""")
open(path, "w").write(text)
print("patched " + path)
