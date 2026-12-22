import {
  fragment,
  vertex,
  type CardFx,
  type FxMaterial,
  type FxTexture
} from './program';
import type { Enchantment } from '../types';

const MAX_FACE_EDGE = 1024;
const MAX_FACE_PIXELS = 768 * 1024;
const MAX_CACHED_TEXTURES = 32;
const TEXTURE_GRACE_MS = 15_000;

function compile(gl: WebGL2RenderingContext, source: string, type: number) {
  const shader = gl.createShader(type);
  if (!shader) throw new Error('Shader unavailable');
  gl.shaderSource(shader, source);
  gl.compileShader(shader);
  if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
    const reason = gl.getShaderInfoLog(shader);
    gl.deleteShader(shader);
    throw new Error(reason ?? 'Shader compilation failed');
  }
  return shader;
}

function link(gl: WebGL2RenderingContext, source: string) {
  const program = gl.createProgram();
  const shaders: WebGLShader[] = [];
  try {
    shaders.push(compile(gl, vertex, gl.VERTEX_SHADER));
    shaders.push(compile(gl, source, gl.FRAGMENT_SHADER));
    for (const shader of shaders) gl.attachShader(program, shader);
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS))
      throw new Error(gl.getProgramInfoLog(program) ?? 'Shader link failed');
  } catch (error) {
    gl.deleteProgram(program);
    throw error;
  } finally {
    for (const shader of shaders) gl.deleteShader(shader);
  }
  const uniforms = Array.from(
    { length: Number(gl.getProgramParameter(program, gl.ACTIVE_UNIFORMS)) },
    (_, index) => {
      const active = gl.getActiveUniform(program, index);
      if (!active) throw new Error('Uniform unavailable');
      const { type, name } = active;
      return { type, name, location: gl.getUniformLocation(program, name) };
    }
  );
  return { program, uniforms };
}

async function upload(
  gl: WebGL2RenderingContext,
  fx: Pick<CardFx, 'texture'>,
  binding: FxTexture
) {
  if ('default' in binding) {
    if (binding.default !== 'black' && binding.default !== 'white')
      throw new Error('Unknown default FX texture');
    const texture = gl.createTexture();
    if (!texture || gl.isContextLost()) throw new Error('WebGL unavailable');
    const channel = binding.default === 'white' ? 255 : 0;
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texImage2D(
      gl.TEXTURE_2D,
      0,
      gl.RGBA,
      1,
      1,
      0,
      gl.RGBA,
      gl.UNSIGNED_BYTE,
      new Uint8Array([channel, channel, channel, 255])
    );
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    return texture;
  }
  const pixels = await createImageBitmap(await fx.texture(binding.file), {
    imageOrientation: 'flipY',
    premultiplyAlpha: 'none',
    colorSpaceConversion: 'none'
  });
  const texture = gl.createTexture();
  try {
    if (!texture || gl.isContextLost()) throw new Error('WebGL unavailable');
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texImage2D(
      gl.TEXTURE_2D,
      0,
      binding.colorSpace === 1 ? gl.SRGB8_ALPHA8 : gl.RGBA8,
      gl.RGBA,
      gl.UNSIGNED_BYTE,
      pixels
    );
    const wrap = [gl.REPEAT, gl.CLAMP_TO_EDGE, gl.MIRRORED_REPEAT];
    gl.texParameteri(
      gl.TEXTURE_2D,
      gl.TEXTURE_WRAP_S,
      wrap[binding.wrap[0]] ?? gl.CLAMP_TO_EDGE
    );
    gl.texParameteri(
      gl.TEXTURE_2D,
      gl.TEXTURE_WRAP_T,
      wrap[binding.wrap[1]] ?? gl.CLAMP_TO_EDGE
    );
    const base = binding.filter === 0 ? gl.NEAREST : gl.LINEAR;
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, base);
    let min: number = base;
    if (binding.mipCount > 1) {
      gl.generateMipmap(gl.TEXTURE_2D);
      gl.texParameteri(
        gl.TEXTURE_2D,
        gl.TEXTURE_MAX_LEVEL,
        binding.mipCount - 1
      );
      min =
        [
          gl.NEAREST_MIPMAP_NEAREST,
          gl.LINEAR_MIPMAP_NEAREST,
          gl.LINEAR_MIPMAP_LINEAR
        ][binding.filter] ?? base;
    }
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, min);
    const requestedAnisotropy = binding.anisotropy ?? binding.aniso ?? 1;
    if (requestedAnisotropy > 1) {
      const extension = gl.getExtension('EXT_texture_filter_anisotropic') as {
        MAX_TEXTURE_MAX_ANISOTROPY_EXT: number;
        TEXTURE_MAX_ANISOTROPY_EXT: number;
      } | null;
      if (extension) {
        const maximum = Number(
          gl.getParameter(extension.MAX_TEXTURE_MAX_ANISOTROPY_EXT)
        );
        if (Number.isFinite(maximum) && maximum > 1) {
          gl.texParameterf(
            gl.TEXTURE_2D,
            extension.TEXTURE_MAX_ANISOTROPY_EXT,
            Math.min(requestedAnisotropy, maximum)
          );
        }
      }
    }
    return texture;
  } catch (error) {
    gl.deleteTexture(texture);
    throw error;
  } finally {
    pixels.close();
  }
}

type TextureEntry = {
  key: string;
  generation: number;
  refs: number;
  ready: Promise<WebGLTexture>;
  evictTimer?: ReturnType<typeof setTimeout>;
};

type FxPass = Pick<FxMaterial, 'values' | 'textures'> & { shader: string };
type Effect = {
  source: Pick<CardFx, 'texture'>;
  prepare: () => Promise<FxPass | null>;
  transparent: boolean;
};
type Face = Effect & {
  canvas: HTMLCanvasElement;
  still: boolean;
  fixedTime?: number;
  visible: boolean;
  loading: boolean;
  dirty: boolean;
  width: number;
  height: number;
  draw?: (time: number) => void;
  releaseTextures: Array<() => void>;
  lastDraw: number;
};

class Renderer {
  buffer = document.createElement('canvas');
  gl: WebGL2RenderingContext | null | undefined;
  faces = new Map<Element, Face>();
  faceList: Face[] = [];
  motion = matchMedia('(prefers-reduced-motion: reduce)');
  programs = new Map<string, ReturnType<typeof link>>();
  textures = new Map<string, TextureEntry>();
  generation = 0;
  frame = 0;
  nextFace = 0;
  intersections = new IntersectionObserver((entries) => {
    for (const entry of entries) {
      const face = this.faces.get(entry.target);
      if (!face) continue;
      face.visible = entry.isIntersecting;
      if (face.visible && !face.loading) void this.prepare(face);
    }
    this.schedule();
  });
  sizes = new ResizeObserver((entries) => {
    for (const entry of entries) {
      const face = this.faces.get(entry.target);
      if (!face) continue;
      face.width =
        face.canvas.clientWidth || Math.round(entry.contentRect.width);
      face.height =
        face.canvas.clientHeight || Math.round(entry.contentRect.height);
      face.dirty = true;
    }
    this.schedule();
  });
  constructor() {
    this.buffer.addEventListener('webglcontextlost', (event) => {
      event.preventDefault();
      this.generation++;
      this.programs.clear();
      this.clearTextures(false);
      for (const face of this.faces.values()) {
        for (const release of face.releaseTextures.splice(0)) release();
        face.canvas.width = face.canvas.height = 0;
        face.draw = undefined;
        face.dirty = true;
        face.loading = false;
      }
      this.schedule();
    });
    this.buffer.addEventListener('webglcontextrestored', () => {
      for (const face of this.faces.values())
        if (face.visible) void this.prepare(face);
    });
  }
  clearTextures(deleteGpu: boolean) {
    const gl = deleteGpu ? this.gl : null;
    for (const entry of this.textures.values()) {
      if (entry.evictTimer !== undefined) {
        clearTimeout(entry.evictTimer);
        entry.evictTimer = undefined;
      }
      if (gl && !gl.isContextLost()) {
        void entry.ready.then(
          (texture) =>
            gl.isContextLost() ? undefined : gl.deleteTexture(texture),
          () => undefined
        );
      }
    }
    this.textures.clear();
  }
  evictTextureEntry(entry: TextureEntry, gl: WebGL2RenderingContext) {
    if (entry.evictTimer !== undefined) {
      clearTimeout(entry.evictTimer);
      entry.evictTimer = undefined;
    }
    if (this.textures.get(entry.key) === entry) {
      this.textures.delete(entry.key);
    }
    void entry.ready.then(
      (texture) => (gl.isContextLost() ? undefined : gl.deleteTexture(texture)),
      () => undefined
    );
  }
  pruneTextureLru(gl: WebGL2RenderingContext) {
    if (this.textures.size <= MAX_CACHED_TEXTURES) return;
    for (const entry of this.textures.values()) {
      if (this.textures.size <= MAX_CACHED_TEXTURES) break;
      if (entry.refs === 0) {
        this.evictTextureEntry(entry, gl);
      }
    }
  }
  acquireTexture(
    gl: WebGL2RenderingContext,
    face: Face,
    binding: FxTexture
  ): Promise<WebGLTexture> {
    const key =
      'default' in binding
        ? binding.default
        : JSON.stringify([
            binding.file,
            binding.colorSpace,
            binding.wrap,
            binding.filter,
            binding.mipCount,
            binding.mipBias,
            binding.anisotropy ?? binding.aniso
          ]);
    const generation = this.generation;
    let entry = this.textures.get(key);
    if (entry && entry.generation === generation) {
      if (entry.evictTimer !== undefined) {
        clearTimeout(entry.evictTimer);
        entry.evictTimer = undefined;
      }
      entry.refs++;
      this.textures.delete(key);
      this.textures.set(key, entry);
    } else {
      const created: TextureEntry = {
        key,
        generation,
        refs: 1,
        ready: upload(gl, face.source, binding).then(
          (texture) => {
            if (
              this.generation !== generation ||
              this.textures.get(key) !== created
            ) {
              if (!gl.isContextLost()) gl.deleteTexture(texture);
              throw new Error('Stale FX texture');
            }
            return texture;
          },
          (error: unknown) => {
            if (this.textures.get(key) === created) {
              this.textures.delete(key);
            }
            throw error;
          }
        )
      };
      this.textures.set(key, created);
      entry = created;
      this.pruneTextureLru(gl);
    }
    const acquired = entry;
    face.releaseTextures.push(() => {
      if (acquired.refs > 0) acquired.refs--;
      if (acquired.refs > 0) return;
      if (
        acquired.generation !== this.generation ||
        this.textures.get(key) !== acquired
      ) {
        return;
      }
      this.pruneTextureLru(gl);
      if (this.textures.get(key) !== acquired) return;
      acquired.evictTimer = setTimeout(() => {
        acquired.evictTimer = undefined;
        if (
          acquired.refs === 0 &&
          acquired.generation === this.generation &&
          this.textures.get(key) === acquired
        ) {
          this.evictTextureEntry(acquired, gl);
        }
      }, TEXTURE_GRACE_MS);
    });
    return acquired.ready;
  }
  preference = () => {
    for (const face of this.faces.values()) face.dirty = true;
    this.schedule();
  };
  hasPendingWork() {
    if (document.hidden) return false;
    for (const face of this.faces.values()) {
      if (
        face.visible &&
        face.draw &&
        (face.dirty ||
          !(face.still || face.fixedTime !== undefined || this.motion.matches))
      ) {
        return true;
      }
    }
    return false;
  }
  schedule = () => {
    const needed = this.hasPendingWork();
    if (needed && !this.frame)
      this.frame = requestAnimationFrame((timestamp) => {
        this.frame = 0;
        const faces = this.faceList;
        const count = faces.length;
        const deadline = performance.now() + 6;
        let draws = 0;
        for (let i = 0; i < count; i++) {
          const index = this.nextFace % count;
          this.nextFace = (index + 1) % count;
          const face = faces[index];
          if (!face || !face.visible || !face.draw) continue;
          const still =
            face.still || face.fixedTime !== undefined || this.motion.matches;
          if (!face.dirty && (still || timestamp - face.lastDraw < 32))
            continue;
          face.lastDraw = timestamp;
          face.draw(face.fixedTime ?? (still ? 1 : timestamp / 1000));
          face.dirty = false;
          if (++draws === 12 || performance.now() >= deadline) break;
        }
        this.schedule();
      });
    if (!needed && this.frame) {
      cancelAnimationFrame(this.frame);
      this.frame = 0;
    }
  };
  async prepare(face: Face) {
    if (this.gl === undefined)
      this.gl = this.buffer.getContext('webgl2', {
        alpha: true,
        premultipliedAlpha: true,
        antialias: false
      });
    const gl = this.gl;
    if (!gl || gl.isContextLost()) return;
    face.loading = true;
    const generation = this.generation;
    const current = () =>
      generation === this.generation && this.faces.get(face.canvas) === face;
    try {
      const material = await face.prepare();
      if (!material || !current()) return;
      const source = material.shader;
      const shader = this.programs.get(source) ?? link(gl, source);
      this.programs.set(source, shader);
      const bindings = await Promise.all(
        shader.uniforms.map(async ({ type, name, location }) => {
          if (type === gl.SAMPLER_2D) {
            const binding = material.textures[name];
            if (!binding) throw new Error('Missing FX texture ' + name);
            return {
              location,
              texture: await this.acquireTexture(gl, face, binding)
            };
          }
          if (name === 'seconds') return { location };
          // Socket canvases include name layouts. Enchantments supply their own art aspect.
          if (name === 'aspect' && material.values.aspect === undefined)
            return { location, canvasAspect: true };
          const rawValue = name.endsWith('_MipBias')
            ? (() => {
                const texture =
                  material.textures[name.slice(0, -'_MipBias'.length)];
                return texture && 'mipBias' in texture
                  ? (texture.mipBias ?? 0)
                  : 0;
              })()
            : name.endsWith('_ST')
              ? material.textures[name.slice(0, -3)]?.st
              : material.values[name];
          if (typeof rawValue !== 'number' && !Array.isArray(rawValue))
            throw new Error('Missing FX uniform ' + name);
          const value = Array.isArray(rawValue)
            ? type === gl.FLOAT_VEC2
              ? rawValue.slice(0, 2)
              : type === gl.FLOAT_VEC3
                ? rawValue.slice(0, 3)
                : rawValue
            : rawValue;
          return { location, value, type };
        })
      );
      if (!current()) return;
      const ctx = face.canvas.getContext('2d', { alpha: face.transparent });
      if (!ctx) return;
      face.draw = (seconds) => {
        if (gl.isContextLost()) return;
        const { canvas } = face;
        let w = face.width;
        let h = face.height;
        if (w <= 0 || h <= 0) {
          w = canvas.clientWidth;
          h = canvas.clientHeight;
          face.width = w;
          face.height = h;
        }
        if (w <= 0 || h <= 0) return;
        const scale = Math.min(
          devicePixelRatio,
          MAX_FACE_EDGE / Math.max(w, h),
          Math.sqrt(MAX_FACE_PIXELS / (w * h))
        );
        const width = Math.max(1, Math.round(w * scale));
        const height = Math.max(1, Math.round(h * scale));
        if (canvas.width !== width) canvas.width = width;
        if (canvas.height !== height) canvas.height = height;
        if (this.buffer.width < width) this.buffer.width = width;
        if (this.buffer.height < height) this.buffer.height = height;
        gl.viewport(0, 0, width, height);
        if (face.transparent) {
          gl.clearColor(0, 0, 0, 0);
          gl.clear(gl.COLOR_BUFFER_BIT);
          // Replace the previous frame, including pixels now fully transparent.
          ctx.globalCompositeOperation = 'copy';
        }
        gl.useProgram(shader.program);
        let unit = 0;
        for (const binding of bindings) {
          if (binding.canvasAspect) {
            gl.uniform1f(binding.location, width / height);
          } else if (binding.texture) {
            gl.activeTexture(gl.TEXTURE0 + unit);
            gl.bindTexture(gl.TEXTURE_2D, binding.texture);
            gl.uniform1i(binding.location, unit++);
          } else if (Array.isArray(binding.value)) {
            if (binding.type === gl.FLOAT_VEC4)
              gl.uniform4fv(binding.location, binding.value);
            if (binding.type === gl.FLOAT_VEC3)
              gl.uniform3fv(binding.location, binding.value);
            if (binding.type === gl.FLOAT_VEC2)
              gl.uniform2fv(binding.location, binding.value);
          } else gl.uniform1f(binding.location, binding.value ?? seconds);
        }
        gl.drawArrays(gl.TRIANGLES, 0, 3);
        ctx.drawImage(
          this.buffer,
          0,
          this.buffer.height - height,
          width,
          height,
          0,
          0,
          width,
          height
        );
      };
      this.schedule();
    } catch {
      // Failed resources leave the underlying illustration visible.
    }
  }
  add(face: Face) {
    if (!this.faces.size) {
      this.motion.addEventListener('change', this.preference);
      document.addEventListener('visibilitychange', this.schedule);
    }
    face.width = face.canvas.clientWidth;
    face.height = face.canvas.clientHeight;
    this.faces.set(face.canvas, face);
    this.faceList.push(face);
    this.intersections.observe(face.canvas);
    this.sizes.observe(face.canvas);
    return () => {
      this.intersections.unobserve(face.canvas);
      this.sizes.unobserve(face.canvas);
      this.faces.delete(face.canvas);
      const listIndex = this.faceList.indexOf(face);
      if (listIndex >= 0) this.faceList.splice(listIndex, 1);
      for (const release of face.releaseTextures.splice(0)) release();
      face.canvas.width = face.canvas.height = 0;
      this.schedule();
      if (!this.faces.size) {
        this.intersections.disconnect();
        this.sizes.disconnect();
        this.motion.removeEventListener('change', this.preference);
        document.removeEventListener('visibilitychange', this.schedule);
        this.generation++;
        for (const { program } of this.programs.values())
          this.gl?.deleteProgram(program);
        this.buffer.width = this.buffer.height = 0;
        this.clearTextures(true);
        this.programs.clear();
      }
    };
  }
}
let shared: Renderer | undefined;
export function observeFx(
  canvas: HTMLCanvasElement,
  source: CardFx,
  enchant: Enchantment,
  still: boolean,
  fixedTime?: number
) {
  return observeEffect(
    canvas,
    {
      source,
      transparent: false,
      async prepare() {
        const material = await source.material();
        const main = material.textures['_MainTex'];
        if (!main || 'default' in main) return null;
        const slots = { small: 1, medium: 2, large: 3 }[material.size];
        const tinyMode =
          material.size !== 'small' &&
          (!!source.tiny || (source.slots != null && source.slots < slots));
        const shader = await fragment(material, enchant, tinyMode);
        return shader
          ? {
              shader,
              textures: material.textures,
              values: { ...material.values, aspect: slots / 2 }
            }
          : null;
      }
    },
    still,
    fixedTime
  );
}

export function observeEffect(
  canvas: HTMLCanvasElement,
  effect: Effect,
  still: boolean,
  fixedTime?: number
) {
  if (
    typeof IntersectionObserver === 'undefined' ||
    typeof ResizeObserver === 'undefined'
  )
    return;
  shared ??= new Renderer();
  return shared.add({
    canvas,
    ...effect,
    still,
    fixedTime,
    visible: false,
    dirty: true,
    width: canvas.clientWidth,
    height: canvas.clientHeight,
    releaseTextures: [],
    lastDraw: 0,
    loading: false
  });
}
