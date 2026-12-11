/**
 * Text cut off with an ellipsis gets its full wording as a tooltip on hover, everywhere in the app
 * (design review Dec 2026: load names, stat labels and company names were cut off with no way to
 * read them). Runs once from AppComponent; elements that already have a title keep it.
 */
export function installOverflowTitles(doc: Document = document): () => void {
  const onOver = (ev: Event) => {
    let el = ev.target as HTMLElement | null;
    for (let depth = 0; el && depth < 4; depth++, el = el!.parentElement) {
      if (el.hasAttribute('title') && !el.hasAttribute('data-overflow-title')) return;
      if (el.scrollWidth <= el.clientWidth + 1 && el.scrollHeight <= el.clientHeight + 1) continue;
      const cs = getComputedStyle(el);
      const clipsX = cs.textOverflow === 'ellipsis' && el.scrollWidth > el.clientWidth + 1;
      const clipsLines = cs.webkitLineClamp !== 'none' && cs.webkitLineClamp !== '' && el.scrollHeight > el.clientHeight + 1;
      if (!clipsX && !clipsLines) continue;
      const text = (el.innerText || el.textContent || '').replace(/\s+/g, ' ').trim();
      if (text) { el.setAttribute('title', text); el.setAttribute('data-overflow-title', ''); }
      return;
    }
  };
  doc.addEventListener('mouseover', onOver, { capture: true, passive: true });
  return () => doc.removeEventListener('mouseover', onOver, { capture: true });
}
