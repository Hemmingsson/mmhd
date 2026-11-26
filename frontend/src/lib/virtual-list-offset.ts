/** Track a virtual list's origin inside a shared scrolling surface, including late-loading
 * headers and preceding lists. Measurements are coalesced into one frame, not per row. */
export function observeListOffset(
  host: HTMLElement,
  scroller: HTMLElement,
  horizontal: boolean,
  update: (offset: number) => void
): () => void {
  let frame = 0;
  let stopped = false;
  const measure = () => {
    frame = 0;
    if (stopped) return;
    const rect = host.getBoundingClientRect();
    const viewport = scroller.getBoundingClientRect();
    const documentScroll = scroller === document.scrollingElement;
    update(
      horizontal
        ? rect.left +
            scroller.scrollLeft -
            (documentScroll ? 0 : viewport.left + scroller.clientLeft)
        : rect.top + scroller.scrollTop - (documentScroll ? 0 : viewport.top + scroller.clientTop)
    );
  };
  const schedule = () => {
    if (!frame && !stopped) frame = requestAnimationFrame(measure);
  };
  const resize = new ResizeObserver(schedule);
  const observeFlow = () => {
    resize.disconnect();
    for (let node: HTMLElement | null = host; node; node = node.parentElement) {
      resize.observe(node);
      if (node === scroller) break;
      for (
        let previous = node.previousElementSibling;
        previous;
        previous = previous.previousElementSibling
      )
        resize.observe(previous);
    }
  };
  observeFlow();
  const mutations = new MutationObserver((records) => {
    if (records.every((record) => host.contains(record.target))) return;
    observeFlow();
    schedule();
  });
  mutations.observe(scroller, { childList: true, subtree: true });
  window.addEventListener('resize', schedule);
  scroller.addEventListener('scroll', schedule, { passive: true });
  schedule();
  return () => {
    stopped = true;
    cancelAnimationFrame(frame);
    resize.disconnect();
    mutations.disconnect();
    window.removeEventListener('resize', schedule);
    scroller.removeEventListener('scroll', schedule);
  };
}
