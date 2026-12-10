/**
 * The 1080 × 1350 PNG share card of an encounter review, drawn with Canvas 2D.
 * The share dialog imports it on open, so no route bundle carries it. Every
 * label arrives in the model: the copy lives in site-copy.ts.
 */
import { encodeQr } from './qr-code';
import { reviewIconSrc } from './review-ids';

export const SHARE_CARD_WIDTH = 1080;
export const SHARE_CARD_HEIGHT = 1350;

/** Encounter art from the card catalog: one image, or a scene with a portrait over it. */
export type ShareCardArt = {
  src: string;
  portrait: string | null;
  /** The portrait fills the frame from the top, as the page draws it. */
  fullBleed: boolean;
};

export type ShareCardModel = {
  heading: string;
  hero: string;
  heroColor: string;
  /** Hero portrait URL from `@bazaarplusplus/ui/game` (`useCardCatalog().heroIcon`), or null. */
  heroPortrait: string | null;
  /** "10 胜 2 负 · 第 12 天"; null when unknown. */
  record: string | null;
  titleId: string | null;
  titleName: string | null;
  titleDescription: string | null;
  /** "AI 一选吻合": the label over `score`. */
  matchLabel: string;
  /** "43 / 65": matched choices over scored ones, or the too-few label. */
  score: string;
  /** `score` is the too-few label, drawn as text rather than a number. */
  scoreMissing: boolean;
  /** "66% · 前二 89%", or the choice count under the too-few label. */
  detail: string;
  badges: Array<{ id: string; name: string }>;
  /** "十胜概率走势". */
  curveHeading: string;
  /** The ten-win chance through the Run, as the page draws it; null without win rates. */
  curve: {
    slots: number;
    points: Array<{ slot: number; value: number }>;
    /** "第 2 天" where each day starts. */
    days: Array<{ slot: number; label: string }>;
    /** The highlighted hours, where each one lands. */
    marks: Array<{ slot: number; value: number; tag: string | null }>;
    /** "最高 99% · 最终 100%". */
    summary: string;
  } | null;
  momentsHeading: string;
  /** The mark on a skipped option that was the AI 1st pick. */
  aiFirstLabel: string;
  moments: Array<{
    when: string;
    tag: string | null;
    tagLabel: string | null;
    /** "十胜 +50%": the hour's ten-win chance change; null when it did not move. */
    winRateDelta: string | null;
    winRateTone: 'up' | 'down' | null;
    name: string | null;
    pickedArt: ShareCardArt | null;
    /** The other options on offer, in offer order. */
    altOptions: Array<{
      name: string;
      art: ShareCardArt | null;
      aiFirst: boolean;
      winRate: number | null;
    }>;
  }>;
  brand: string;
  /** The full link the QR code opens; null without a share id. */
  shareUrl: string | null;
  /** The link as printed, without the scheme. */
  shareUrlText: string | null;
  shareIdText: string | null;
};

export type ShareCardImages = {
  brand: CanvasImageSource | null;
  heroPortrait?: CanvasImageSource | null;
  title: CanvasImageSource | null;
  badges: Map<string, CanvasImageSource>;
  /** Tag icons by tag id. */
  tags?: Map<string, CanvasImageSource>;
  /** Encounter art by URL. */
  art?: Map<string, CanvasImageSource>;
};

/** Dark theme values of design/tokens.json; a canvas cannot read CSS variables. */
const C = {
  canvas: '#11100f',
  sidebar: '#171615',
  panel: '#1d1c1a',
  hover: '#262422',
  line: '#2a2826',
  lineStrong: '#3a3733',
  text1: '#edebe7',
  text2: '#a5a19a',
  text3: '#95908a',
  accent: '#ee8e1f',
  success: '#45b26b',
  gold: '#ffd64a',
  legendary: '#ff6f60',
  diamond: '#4fbaff',
  silver: '#d7dce4',
  bronze: '#c99476'
} as const;

const FONT =
  "-apple-system, BlinkMacSystemFont, 'Segoe UI Variable Text', 'Segoe UI', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei UI', 'Microsoft YaHei', 'Noto Sans SC', sans-serif";

/** The same tones as `[data-review-tag]` in global.css. */
const TAG_COLORS: Record<string, string> = {
  brilliant: C.gold,
  giant_slay: C.legendary,
  lucky_hit: C.diamond,
  masterstroke: C.success,
  bold_bet: C.accent,
  missed_chance: C.bronze
};

const PAD = 72;
/** The QR plate sets the footer's height. */
const QR_PLATE = 180;
const FOOTER_HEIGHT = QR_PLATE + 16;
const INNER = SHARE_CARD_WIDTH - PAD * 2;

type Ctx = CanvasRenderingContext2D;

function font(ctx: Ctx, weight: number, size: number) {
  ctx.font = `${weight} ${size}px ${FONT}`;
}

function roundRect(
  ctx: Ctx,
  x: number,
  y: number,
  w: number,
  h: number,
  r: number
) {
  const radius = Math.min(r, w / 2, h / 2);
  ctx.beginPath();
  ctx.moveTo(x + radius, y);
  ctx.arcTo(x + w, y, x + w, y + h, radius);
  ctx.arcTo(x + w, y + h, x, y + h, radius);
  ctx.arcTo(x, y + h, x, y, radius);
  ctx.arcTo(x, y, x + w, y, radius);
  ctx.closePath();
}

function alpha(hex: string, value: number): string {
  const n = Number.parseInt(hex.slice(1), 16);
  return `rgba(${(n >> 16) & 255}, ${(n >> 8) & 255}, ${n & 255}, ${value})`;
}

/** The largest size from `size` down to `min` that fits `max` pixels, else `min`. */
function fitSize(
  ctx: Ctx,
  text: string,
  weight: number,
  size: number,
  min: number,
  max: number
): number {
  for (let s = size; s > min; s -= 2) {
    font(ctx, weight, s);
    if (ctx.measureText(text).width <= max) return s;
  }
  font(ctx, weight, min);
  return min;
}

/** The text, cut with "…" to fit `max` pixels. */
function fit(ctx: Ctx, text: string, max: number): string {
  if (ctx.measureText(text).width <= max) return text;
  let end = text.length;
  while (end > 0 && ctx.measureText(`${text.slice(0, end)}…`).width > max)
    end--;
  return `${text.slice(0, end)}…`;
}

function diamond(ctx: Ctx, cx: number, cy: number, r: number, color: string) {
  ctx.beginPath();
  ctx.moveTo(cx, cy - r);
  ctx.lineTo(cx + r, cy);
  ctx.lineTo(cx, cy + r);
  ctx.lineTo(cx - r, cy);
  ctx.closePath();
  ctx.fillStyle = color;
  ctx.fill();
}

function drawHeader(
  ctx: Ctx,
  model: ShareCardModel,
  images: ShareCardImages
): number {
  // The hero's color runs along the top edge.
  ctx.fillStyle = model.heroColor;
  ctx.fillRect(0, 0, SHARE_CARD_WIDTH, 12);

  let y = PAD + 8;
  ctx.textBaseline = 'middle';
  let heroX = PAD;
  if (images.heroPortrait) {
    const size = 56;
    const cx = PAD + size / 2;
    const cy = y + 26;
    ctx.save();
    ctx.beginPath();
    ctx.arc(cx, cy, size / 2, 0, Math.PI * 2);
    ctx.closePath();
    ctx.clip();
    ctx.drawImage(images.heroPortrait, PAD, cy - size / 2, size, size);
    ctx.restore();
    ctx.beginPath();
    ctx.arc(cx, cy, size / 2, 0, Math.PI * 2);
    ctx.lineWidth = 2;
    ctx.strokeStyle = alpha(model.heroColor, 0.72);
    ctx.stroke();
    heroX = PAD + size + 18;
  } else {
    diamond(ctx, PAD + 10, y + 26, 10, model.heroColor);
    heroX = PAD + 34;
  }
  font(ctx, 700, 44);
  ctx.fillStyle = C.text1;
  ctx.textAlign = 'left';
  const hero = fit(ctx, model.hero, INNER * 0.5);
  ctx.fillText(hero, heroX, y + 26);
  if (model.record) {
    const heroWidth = ctx.measureText(hero).width;
    font(ctx, 500, 30);
    ctx.fillStyle = C.text2;
    ctx.fillText(
      fit(ctx, model.record, PAD + INNER - (heroX + heroWidth + 24)),
      heroX + heroWidth + 24,
      y + 28
    );
  }
  y += 72;

  font(ctx, 500, 26);
  ctx.fillStyle = C.text3;
  ctx.fillText(model.heading, PAD, y + 14);
  y += 44;

  // Title emblem (when available), title, and the match rate on the right.
  const box = 128;
  let x = PAD;
  if (images.title) {
    ctx.drawImage(images.title, x, y, box, box);
    x += box + 28;
  }

  const scoreRight = PAD + INNER;
  ctx.textAlign = 'right';
  font(ctx, 500, 24);
  ctx.fillStyle = C.text3;
  ctx.fillText(model.matchLabel, scoreRight, y + 10);
  let scoreWidth = Math.max(ctx.measureText(model.matchLabel).width, 200);
  ctx.fillStyle = model.scoreMissing ? C.text2 : C.text1;
  if (model.scoreMissing) font(ctx, 600, 40);
  else fitSize(ctx, model.score, 700, 88, 56, INNER * 0.4);
  ctx.fillText(model.score, scoreRight, y + 72);
  scoreWidth = Math.max(scoreWidth, ctx.measureText(model.score).width);
  font(ctx, 500, 24);
  ctx.fillStyle = C.text2;
  ctx.fillText(model.detail, scoreRight, y + 134);
  scoreWidth = Math.max(scoreWidth, ctx.measureText(model.detail).width);
  ctx.textAlign = 'left';

  const titleWidth = scoreRight - scoreWidth - 32 - x;
  if (model.titleName) {
    fitSize(ctx, model.titleName, 700, 52, 36, titleWidth);
    ctx.fillStyle = C.text1;
    ctx.fillText(fit(ctx, model.titleName, titleWidth), x, y + 44);
  }
  if (model.titleDescription) {
    fitSize(ctx, model.titleDescription, 400, 26, 22, titleWidth);
    ctx.fillStyle = C.text2;
    ctx.fillText(fit(ctx, model.titleDescription, titleWidth), x, y + 100);
  }
  return y + Math.max(box, 150) + 28;
}

function drawBadges(
  ctx: Ctx,
  model: ShareCardModel,
  images: ShareCardImages,
  top: number
): number {
  if (model.badges.length === 0) return top;
  const height = 56;
  const gap = 12;
  font(ctx, 600, 26);
  let x = PAD;
  let y = top;
  for (const badge of model.badges) {
    const width = Math.min(ctx.measureText(badge.name).width + 96, INNER);
    if (x > PAD && x + width > PAD + INNER) {
      x = PAD;
      y += height + gap;
    }
    roundRect(ctx, x, y, width, height, height / 2);
    ctx.fillStyle = C.sidebar;
    ctx.fill();
    ctx.lineWidth = 2;
    ctx.strokeStyle = C.lineStrong;
    ctx.stroke();
    const icon = images.badges.get(badge.id);
    if (icon) ctx.drawImage(icon, x + 12, y + 8, 40, 40);
    else diamond(ctx, x + 34, y + height / 2, 8, C.accent);
    font(ctx, 600, 26);
    ctx.fillStyle = C.text1;
    ctx.textBaseline = 'middle';
    ctx.fillText(fit(ctx, badge.name, width - 88), x + 64, y + height / 2 + 1);
    x += width + gap;
  }
  return y + height + 28;
}

/** The ten-win chance curve in a panel of `height`: one line, a tick where each day starts. */
function drawCurve(
  ctx: Ctx,
  model: ShareCardModel,
  top: number,
  height: number
) {
  const curve = model.curve;
  if (!curve) return;
  roundRect(ctx, PAD, top, INNER, height, 20);
  ctx.fillStyle = C.sidebar;
  ctx.fill();
  ctx.lineWidth = 2;
  ctx.strokeStyle = C.line;
  ctx.stroke();

  const inset = 28;
  ctx.textBaseline = 'middle';
  font(ctx, 500, 24);
  ctx.textAlign = 'left';
  ctx.fillStyle = C.text3;
  ctx.fillText(model.curveHeading, PAD + inset, top + 34);
  ctx.textAlign = 'right';
  ctx.fillStyle = C.text2;
  ctx.fillText(curve.summary, PAD + INNER - inset, top + 34);

  // The plot: 100% on its top edge, 0% on its bottom edge.
  const scaleWidth = 64;
  const left = PAD + inset + scaleWidth;
  const right = PAD + INNER - inset;
  const plotTop = top + 68;
  const plotBottom = top + height - 46;
  const last = Math.max(curve.slots - 1, 1);
  const x = (slot: number) => left + (slot / last) * (right - left);
  const y = (value: number) =>
    plotBottom -
    (Math.min(Math.max(value, 0), 100) / 100) * (plotBottom - plotTop);

  font(ctx, 500, 20);
  ctx.fillStyle = C.text3;
  for (const value of [100, 50, 0]) {
    ctx.fillText(`${value}%`, left - 14, y(value));
  }

  ctx.fillStyle = C.line;
  for (const day of curve.days.slice(1)) {
    ctx.fillRect(Math.round(x(day.slot)), plotTop, 1, plotBottom - plotTop);
  }
  ctx.fillRect(left, plotBottom, right - left, 2);
  ctx.save();
  ctx.setLineDash([6, 8]);
  ctx.lineWidth = 1;
  ctx.strokeStyle = C.lineStrong;
  ctx.beginPath();
  ctx.moveTo(left, y(50));
  ctx.lineTo(right, y(50));
  ctx.stroke();
  ctx.restore();

  const points = curve.points;
  if (points.length > 0) {
    ctx.beginPath();
    ctx.moveTo(x(points[0].slot), plotBottom);
    for (const point of points) ctx.lineTo(x(point.slot), y(point.value));
    ctx.lineTo(x(points[points.length - 1].slot), plotBottom);
    ctx.closePath();
    ctx.fillStyle = alpha(C.accent, 0.12);
    ctx.fill();
    ctx.beginPath();
    points.forEach((point, i) => {
      if (i === 0) ctx.moveTo(x(point.slot), y(point.value));
      else ctx.lineTo(x(point.slot), y(point.value));
    });
    ctx.lineWidth = 4;
    ctx.lineJoin = 'round';
    ctx.lineCap = 'round';
    ctx.strokeStyle = C.accent;
    ctx.stroke();
  }

  for (const mark of curve.marks) {
    ctx.beginPath();
    ctx.arc(x(mark.slot), y(mark.value), 9, 0, Math.PI * 2);
    ctx.fillStyle = (mark.tag && TAG_COLORS[mark.tag]) || C.text2;
    ctx.fill();
    ctx.lineWidth = 3;
    ctx.strokeStyle = C.canvas;
    ctx.stroke();
  }

  // Day labels start at their day; one that would touch the last is left out.
  font(ctx, 500, 20);
  ctx.textAlign = 'left';
  ctx.fillStyle = C.text3;
  let edge = -Infinity;
  for (const day of curve.days) {
    const start = x(day.slot);
    const end = start + ctx.measureText(day.label).width;
    if (start < edge + 20 || end > right) continue;
    ctx.fillText(day.label, start, plotBottom + 24);
    edge = end;
  }
}

/** Encounter art in a rounded square: the scene cropped to fill it, the portrait standing on its base. */
function drawArt(
  ctx: Ctx,
  art: ShareCardArt | null,
  images: ShareCardImages,
  x: number,
  y: number,
  size: number,
  radius: number
) {
  roundRect(ctx, x, y, size, size, radius);
  ctx.fillStyle = C.hover;
  ctx.fill();
  const scene = art ? images.art?.get(art.src) : undefined;
  const portrait = art?.portrait ? images.art?.get(art.portrait) : undefined;
  if (scene || portrait) {
    ctx.save();
    roundRect(ctx, x, y, size, size, radius);
    ctx.clip();
    if (scene) drawCover(ctx, scene, x, y, size, size, 0.35);
    if (portrait) {
      if (art?.fullBleed) drawCover(ctx, portrait, x, y, size, size, 0);
      else drawContain(ctx, portrait, x, y, size, size);
    }
    ctx.restore();
  }
  roundRect(ctx, x, y, size, size, radius);
  ctx.lineWidth = 2;
  ctx.strokeStyle = C.lineStrong;
  ctx.stroke();
}

function imageSize(image: CanvasImageSource): [number, number] {
  const { width, height } = image as { width?: unknown; height?: unknown };
  return typeof width === 'number' &&
    typeof height === 'number' &&
    width > 0 &&
    height > 0
    ? [width, height]
    : [1, 1];
}

/** Fills the box and crops the rest; `focusY` places the crop from top (0) to bottom (1). */
function drawCover(
  ctx: Ctx,
  image: CanvasImageSource,
  x: number,
  y: number,
  w: number,
  h: number,
  focusY: number
) {
  const [iw, ih] = imageSize(image);
  const scale = Math.max(w / iw, h / ih);
  const sw = w / scale;
  const sh = h / scale;
  ctx.drawImage(image, (iw - sw) / 2, (ih - sh) * focusY, sw, sh, x, y, w, h);
}

/** Fits the whole image, centred and standing on the bottom edge. */
function drawContain(
  ctx: Ctx,
  image: CanvasImageSource,
  x: number,
  y: number,
  w: number,
  h: number
) {
  const [iw, ih] = imageSize(image);
  const scale = Math.min((w * 1.1) / iw, h / ih);
  const dw = iw * scale;
  const dh = ih * scale;
  ctx.drawImage(image, x + (w - dw) / 2, y + h - dh, dw, dh);
}

/** The space the moments take above the footer, from the heading to the last row. */
const MOMENT_ROW = 88;
const MOMENT_GAP = 12;
const MOMENT_HEAD = 42;

function momentsHeight(model: ShareCardModel): number {
  const count = Math.min(model.moments.length, 3);
  return count === 0
    ? 0
    : MOMENT_HEAD + count * MOMENT_ROW + (count - 1) * MOMENT_GAP;
}

function drawMoments(
  ctx: Ctx,
  model: ShareCardModel,
  images: ShareCardImages,
  top: number,
  bottom: number,
  maxRow: number
) {
  if (model.moments.length === 0) return;
  ctx.textBaseline = 'middle';
  font(ctx, 500, 26);
  ctx.fillStyle = C.text3;
  ctx.textAlign = 'left';
  ctx.fillText(model.momentsHeading, PAD, top + 14);
  const gap = MOMENT_GAP;
  const start = top + MOMENT_HEAD;
  const moments = model.moments.slice(0, 3);
  const height = Math.min(
    maxRow,
    (bottom - start - gap * (moments.length - 1)) / moments.length
  );
  moments.forEach((moment, i) => {
    const y = start + i * (height + gap);
    const tone = (moment.tag && TAG_COLORS[moment.tag]) || C.lineStrong;
    roundRect(ctx, PAD, y, INNER, height, 16);
    ctx.fillStyle = C.panel;
    ctx.fill();
    ctx.lineWidth = 2;
    ctx.strokeStyle = C.line;
    ctx.stroke();
    ctx.save();
    roundRect(ctx, PAD, y, INNER, height, 16);
    ctx.clip();
    ctx.fillStyle = tone;
    ctx.fillRect(PAD, y, 8, height);
    ctx.restore();

    const thumb = Math.round(Math.min(80, height - 24));
    drawArt(
      ctx,
      moment.pickedArt,
      images,
      PAD + 28,
      y + (height - thumb) / 2,
      thumb,
      12
    );
    const left = PAD + 28 + thumb + 22;
    const edge = PAD + INNER - 28;
    const hasAlt = moment.altOptions.length > 0;
    const topY = hasAlt ? y + height * 0.3 : y + height / 2;

    // Top line: the pick, then its tag and when, on the right.
    let right = edge;
    ctx.textAlign = 'right';
    font(ctx, 500, 22);
    ctx.fillStyle = C.text3;
    ctx.fillText(moment.when, right, topY + 1);
    right -= ctx.measureText(moment.when).width + 18;
    if (moment.tagLabel) {
      font(ctx, 600, 22);
      const icon = moment.tag ? images.tags?.get(moment.tag) : undefined;
      const iconSize = 26;
      const pill =
        ctx.measureText(moment.tagLabel).width + 28 + (icon ? iconSize + 4 : 0);
      roundRect(ctx, right - pill, topY - 18, pill, 36, 18);
      ctx.fillStyle = alpha(tone, 0.16);
      ctx.fill();
      ctx.textAlign = 'left';
      let tx = right - pill + 14;
      if (icon) {
        ctx.drawImage(icon, tx - 2, topY - iconSize / 2, iconSize, iconSize);
        tx += iconSize + 2;
      }
      ctx.fillStyle = tone;
      ctx.fillText(moment.tagLabel, tx, topY + 1);
      right -= pill + 12;
    }
    if (moment.winRateDelta) {
      const color = moment.winRateTone === 'down' ? C.bronze : C.success;
      font(ctx, 700, 24);
      const pill = ctx.measureText(moment.winRateDelta).width + 24;
      roundRect(ctx, right - pill, topY - 18, pill, 36, 18);
      ctx.fillStyle = alpha(color, 0.14);
      ctx.fill();
      ctx.lineWidth = 2;
      ctx.strokeStyle = alpha(color, 0.32);
      ctx.stroke();
      ctx.textAlign = 'left';
      ctx.fillStyle = color;
      ctx.fillText(moment.winRateDelta, right - pill + 12, topY + 1);
      right -= pill + 20;
    } else if (moment.tagLabel) {
      right -= 8;
    }
    ctx.textAlign = 'left';
    if (moment.name) {
      font(ctx, 600, 30);
      ctx.fillStyle = C.text1;
      ctx.fillText(fit(ctx, moment.name, right - left), left, topY + 1);
    }
    if (!hasAlt) return;

    // Bottom line: each skipped option as small art and its name.
    const lineY = y + height * 0.7;
    const mini = 34;
    let x = left;
    for (const option of moment.altOptions) {
      const room = edge - x;
      if (room < mini + 60) break;
      drawArt(ctx, option.art, images, x, lineY - mini / 2, mini, 7);
      x += mini + 10;
      font(ctx, 500, 22);
      const label =
        option.winRate === null
          ? option.name
          : `${option.name} ${option.winRate}%`;
      const badge = option.aiFirst ? model.aiFirstLabel : null;
      font(ctx, 600, 20);
      const badgeWidth = badge ? ctx.measureText(badge).width + 20 : 0;
      font(ctx, 500, 22);
      const text = fit(
        ctx,
        label,
        Math.max(edge - x - (badge ? badgeWidth + 10 : 0), 24)
      );
      ctx.fillStyle = C.text2;
      ctx.fillText(text, x, lineY + 1);
      x += ctx.measureText(text).width + 10;
      if (badge) {
        roundRect(ctx, x, lineY - 15, badgeWidth, 30, 6);
        ctx.fillStyle = alpha(C.accent, 0.14);
        ctx.fill();
        ctx.lineWidth = 2;
        ctx.strokeStyle = alpha(C.accent, 0.32);
        ctx.stroke();
        font(ctx, 600, 20);
        ctx.fillStyle = C.accent;
        ctx.fillText(badge, x + 10, lineY + 1);
        x += badgeWidth;
      }
      x += 28;
    }
  });
}

function drawQr(
  ctx: Ctx,
  url: string,
  right: number,
  bottom: number,
  plate: number
) {
  const qr = encodeQr(url);
  // Four light modules of quiet zone on every side.
  const module = Math.floor(plate / (qr.size + 8));
  const side = module * (qr.size + 8);
  const x0 = right - side;
  const y0 = bottom - side;
  roundRect(ctx, x0, y0, side, side, 12);
  ctx.fillStyle = '#ffffff';
  ctx.fill();
  ctx.fillStyle = '#000000';
  for (let y = 0; y < qr.size; y++) {
    for (let x = 0; x < qr.size; x++) {
      if (qr.modules[y][x]) {
        ctx.fillRect(
          x0 + (x + 4) * module,
          y0 + (y + 4) * module,
          module,
          module
        );
      }
    }
  }
}

function drawFooter(
  ctx: Ctx,
  model: ShareCardModel,
  images: ShareCardImages,
  top: number
) {
  const bottom = SHARE_CARD_HEIGHT - PAD + 16;
  ctx.fillStyle = C.line;
  ctx.fillRect(PAD, top, INNER, 2);
  const qrPlate = QR_PLATE;
  if (model.shareUrl) drawQr(ctx, model.shareUrl, PAD + INNER, bottom, qrPlate);

  ctx.textBaseline = 'middle';
  const textRight = PAD + INNER - (model.shareUrl ? qrPlate + 32 : 0);
  let y = top + 56;
  let x = PAD;
  if (images.brand) {
    ctx.drawImage(images.brand, x, y - 28, 56, 56);
    x += 72;
  }
  font(ctx, 700, 34);
  ctx.fillStyle = C.text1;
  ctx.fillText(model.brand, x, y);
  y += 58;
  if (model.shareUrlText) {
    font(ctx, 500, 28);
    ctx.fillStyle = C.text2;
    ctx.fillText(fit(ctx, model.shareUrlText, textRight - PAD), PAD, y);
    y += 52;
  }
  if (model.shareIdText) {
    font(ctx, 700, 28);
    const width = ctx.measureText(model.shareIdText).width + 40;
    roundRect(ctx, PAD, y - 26, width, 52, 26);
    ctx.fillStyle = alpha(C.accent, 0.14);
    ctx.fill();
    ctx.lineWidth = 2;
    ctx.strokeStyle = alpha(C.accent, 0.4);
    ctx.stroke();
    ctx.fillStyle = C.accent;
    ctx.fillText(model.shareIdText, PAD + 20, y + 1);
  }
}

/** Draws the whole card; split from the export so tests can run it on a stub context. */
export function drawReviewShareCard(
  ctx: Ctx,
  model: ShareCardModel,
  images: ShareCardImages
) {
  ctx.fillStyle = C.canvas;
  ctx.fillRect(0, 0, SHARE_CARD_WIDTH, SHARE_CARD_HEIGHT);

  let y = drawHeader(ctx, model, images);
  y = drawBadges(ctx, model, images, y);
  const footerTop = SHARE_CARD_HEIGHT - PAD - FOOTER_HEIGHT;
  const momentsBottom = footerTop - 28;
  // The curve takes the room the moments leave; without it the rows grow instead.
  const curveGap = 28;
  const curveHeight = Math.min(
    260,
    momentsBottom - y - momentsHeight(model) - curveGap
  );
  if (model.curve && curveHeight >= 150) {
    drawCurve(ctx, model, y, curveHeight);
    y += curveHeight + curveGap;
    drawMoments(ctx, model, images, y, momentsBottom, 124);
  } else {
    drawMoments(ctx, model, images, y, momentsBottom, 160);
  }
  drawFooter(ctx, model, images, footerTop);
}

/** Resolves null for a file that is missing or not an image; never rejects. */
function loadImage(src: string): Promise<HTMLImageElement | null> {
  return new Promise((resolve) => {
    const image = new Image();
    const timer = setTimeout(() => resolve(null), 4000);
    if (/^https?:\/\//i.test(src)) image.crossOrigin = 'anonymous';
    image.decoding = 'async';
    image.addEventListener(
      'load',
      () => {
        clearTimeout(timer);
        resolve(image.naturalWidth > 0 ? image : null);
      },
      { once: true }
    );
    image.addEventListener(
      'error',
      () => {
        clearTimeout(timer);
        resolve(null);
      },
      { once: true }
    );
    image.src = src;
  });
}

/** Loads same-origin icons and CORS-enabled catalog portraits without tainting the canvas. */
async function loadImages(model: ShareCardModel): Promise<ShareCardImages> {
  const moments = model.moments.slice(0, 3);
  const tagIds = [
    ...new Set(moments.flatMap(({ tag }) => (tag === null ? [] : [tag])))
  ];
  const artUrls = new Set<string>();
  for (const moment of moments) {
    for (const art of [
      moment.pickedArt,
      ...moment.altOptions.map((option) => option.art)
    ]) {
      if (art) artUrls.add(art.src);
      if (art?.portrait) artUrls.add(art.portrait);
    }
  }
  const loadAll = async (sources: string[]) => {
    const loaded = await Promise.all(sources.map(loadImage));
    const map = new Map<string, CanvasImageSource>();
    sources.forEach((source, i) => {
      const image = loaded[i];
      if (image) map.set(source, image);
    });
    return map;
  };
  const [brand, heroPortrait, title, badges, tags, art] = await Promise.all([
    loadImage('/bazaarplusplus-icon.webp'),
    model.heroPortrait ? loadImage(model.heroPortrait) : null,
    model.titleId ? loadImage(reviewIconSrc('titles', model.titleId)) : null,
    loadAll(model.badges.map(({ id }) => reviewIconSrc('badges', id))),
    loadAll(tagIds.map((id) => reviewIconSrc('tags', id))),
    loadAll([...artUrls])
  ]);
  const byId = (ids: string[], kind: 'badges' | 'tags', map: typeof art) =>
    new Map(
      ids.flatMap((id) => {
        const image = map.get(reviewIconSrc(kind, id));
        return image ? [[id, image] as const] : [];
      })
    );
  return {
    brand,
    heroPortrait,
    title,
    badges: byId(
      model.badges.map(({ id }) => id),
      'badges',
      badges
    ),
    tags: byId(tagIds, 'tags', tags),
    art
  };
}

export async function renderReviewShareCard(
  model: ShareCardModel
): Promise<Blob> {
  const canvas = document.createElement('canvas');
  canvas.width = SHARE_CARD_WIDTH;
  canvas.height = SHARE_CARD_HEIGHT;
  const ctx = canvas.getContext('2d');
  if (!ctx) throw new Error('Canvas 2D is unavailable');
  const images = await loadImages(model);
  await document.fonts?.ready;
  drawReviewShareCard(ctx, model, images);
  return new Promise((resolve, reject) =>
    canvas.toBlob(
      (blob) => (blob ? resolve(blob) : reject(new Error('PNG export failed'))),
      'image/png'
    )
  );
}
