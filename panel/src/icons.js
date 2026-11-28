const icons = {
  nest: '<path d="M3.1 14.2c2.3 1.8 5.3 2.5 8.9 2.5s6.6-.7 8.9-2.5M4.6 17.2c2 1.4 4.5 2 7.4 2s5.5-.6 7.4-2M7.1 19.6c1.4 1 3 1.4 4.9 1.4s3.6-.4 4.9-1.4M5.8 13.9V6.7c2.1-.5 4.3.2 6.2 1.8 1.9-1.6 4.1-2.3 6.2-1.8v7.2c-2.2-.1-4.3.5-6.2 1.7-1.9-1.2-4-1.8-6.2-1.7ZM12 8.6v6.4"/>',
  monitor: '<rect x="3" y="4" width="18" height="13" rx="2"/><path d="M8 21h8m-4-4v4"/>',
  book: '<path d="M12 6c-3-2-6-2-9-1v14c3-1 6-1 9 1 3-2 6-2 9-1V5c-3-1-6-1-9 1Zm0 0v14"/>',
  sliders: '<path d="M5 3v7m0 3v8m7-18v13m0 3v2m7-18v3m0 3v12M3 10h4v3H3zm7 6h4v3h-4zm7-10h4v3h-4z"/>',
  exit: '<path d="M10 17l5-5-5-5m5 5H3m10-9h6a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-6"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  arrow: '<path d="M4 12h15m-6-6 6 6-6 6"/>',
  lock: '<rect x="5" y="10" width="14" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 8 0v3m-4 5v2"/>',
  unlock: '<rect x="5" y="10" width="14" height="11" rx="2"/><path d="M8 10V7a4 4 0 0 1 7.6-1.7M12 15v2"/>',
  message: '<path d="M4 5h16v12H9l-5 3V5Zm4 5h8m-8 3h6"/>',
  image: '<rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="9" cy="9" r="1.5"/><path d="m5 18 5-5 3 2 3-4 5 5"/>',
  scan: '<path d="M4 9V4h5m6 0h5v5m0 6v5h-5m-6 0H4v-5M4 12h16"/>',
  history: '<path d="M3 12a9 9 0 1 0 2.6-6.4L3 8m0-4v4h4m5-1v5l3 2"/>',
  folder: '<path d="M3 7a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
  file: '<path d="M6 3h8l4 4v14H6zM14 3v5h4M9 12h6m-6 4h6"/>',
  back: '<path d="M20 12H5m6-6-6 6 6 6"/>',
  up: '<path d="M12 20V5m-6 6 6-6 6 6"/>',
  people: '<circle cx="9" cy="8" r="3"/><path d="M3 20v-2a5 5 0 0 1 5-5h2a5 5 0 0 1 5 5v2M17 5a3 3 0 0 1 0 6m1 3a5 5 0 0 1 3 4v2"/>',
  game: '<path d="M7 7h10a3 3 0 0 1 3 2.3l1.5 5.1A2.5 2.5 0 0 1 17 17l-2-2H9l-2 2a2.5 2.5 0 0 1-4.5-2.6L4 9.3A3 3 0 0 1 7 7Zm0 3v4m-2-2h4m6 0h.01M18 11h.01"/>',
  shield: '<path d="M12 3 4 6v5c0 5 3.7 8.4 8 10 4.3-1.6 8-5 8-10V6Zm-3 9 2 2 4-4"/>',
  info: '<circle cx="12" cy="12" r="9"/><path d="M12 11v5m0-8h.01"/>',
  x: '<path d="m6 6 12 12M6 18 18 6"/>',
  check: '<path d="m5 12 4 4L19 6"/>',
  edit: '<path d="m4 20 4-1L20 7l-3-3L5 16Zm11-14 3 3"/>',
  trash: '<path d="M4 7h16M9 7V4h6v3m-9 0 1 13h10l1-13m-8 4v5m4-5v5"/>',
};

export function renderIcon(element, name = element.dataset.icon) {
  const paths = icons[name];
  if (paths) element.innerHTML = `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${paths}</svg>`;
  return element;
}
