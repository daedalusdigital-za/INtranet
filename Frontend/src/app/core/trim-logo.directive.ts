import { Directive, ElementRef, Input, OnChanges, inject } from '@angular/core';

/**
 * Normalises company logos for tiles/avatars. Uploaded PNGs arrive on wildly different canvases
 * (wide, tall, huge transparent margins), so the same CSS box renders them at different visual
 * sizes. This directive loads the image once, trims it to its opaque bounding box, fits that
 * into a square with a small even margin and swaps the <img> src for the result. Results are
 * cached per URL; on any failure (CORS taint, decode error) the original src is kept.
 *
 *   <img [trimLogo]="companyLogo(code)" alt="">
 */
@Directive({ selector: 'img[trimLogo]', standalone: true })
export class TrimLogoDirective implements OnChanges {
  @Input() trimLogo: string | null | undefined;
  private el = inject<ElementRef<HTMLImageElement>>(ElementRef);

  ngOnChanges(): void {
    const src = this.trimLogo;
    const img = this.el.nativeElement;
    if (!src) { img.removeAttribute('src'); return; }
    img.src = src;
    trimmedLogo(src).then(u => { if (this.trimLogo === src && u !== src) img.src = u; });
  }
}

const CACHE = new Map<string, Promise<string>>();
const OUT = 256, PAD = 0.06, ALPHA = 24;

export function trimmedLogo(src: string): Promise<string> {
  let p = CACHE.get(src);
  if (!p) { p = compute(src).catch(() => src); CACHE.set(src, p); }
  return p;
}

function compute(src: string): Promise<string> {
  return new Promise<string>((resolve, reject) => {
    const im = new Image();
    im.crossOrigin = 'anonymous';
    im.onerror = () => reject(new Error('load'));
    im.onload = () => {
      try {
        // work on a down-scaled copy; some uploads are 7000px wide
        const scale = Math.min(1, 1024 / Math.max(im.naturalWidth, im.naturalHeight));
        const w = Math.max(1, Math.round(im.naturalWidth * scale)), h = Math.max(1, Math.round(im.naturalHeight * scale));
        const c = document.createElement('canvas'); c.width = w; c.height = h;
        const ctx = c.getContext('2d', { willReadFrequently: true })!;
        ctx.drawImage(im, 0, 0, w, h);
        const d = ctx.getImageData(0, 0, w, h).data;
        let x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
          if (d[(y * w + x) * 4 + 3] > ALPHA) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
        }
        if (x1 < 0) { resolve(src); return; }                       // fully transparent — leave it
        const bw = x1 - x0 + 1, bh = y1 - y0 + 1;
        if (bw / w > 0.97 && bh / h > 0.97 && Math.abs(w - h) / Math.max(w, h) < 0.03) { resolve(src); return; } // already a tight square
        const inner = OUT * (1 - PAD * 2), s = Math.min(inner / bw, inner / bh);
        const dw = bw * s, dh = bh * s;
        const o = document.createElement('canvas'); o.width = OUT; o.height = OUT;
        const octx = o.getContext('2d')!;
        octx.imageSmoothingQuality = 'high';
        octx.drawImage(c, x0, y0, bw, bh, (OUT - dw) / 2, (OUT - dh) / 2, dw, dh);
        resolve(o.toDataURL('image/png'));
      } catch (e) { reject(e); }
    };
    im.src = src;
  });
}
