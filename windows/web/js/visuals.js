'use strict';
const paths = {
  pc: 'M4 4H20Q22 4 22 6V15Q22 17 20 17H4Q2 17 2 15V6Q2 4 4 4M12 17V21M7 21H17',
  book: 'M12 6Q6 3 2 5V19Q6 17 12 20Q18 17 22 19V5Q18 3 12 6V20',
  phone: 'M8 2H16Q19 2 19 5V19Q19 22 16 22H8Q5 22 5 19V5Q5 2 8 2M11 18H13',
  palette:
    'M12 22A10 10 0 1 1 22 12Q22 16 17 16H14Q12 16 13 18Q15 22 12 22ZM7 10v.8m4-5v.8m5 1v.8m2 3v.8',
  settings:
    'M3 6H7M13 6H21M3 18H12M18 18H21M7 6a3 3 0 1 0 6 0a3 3 0 1 0-6 0M12 18a3 3 0 1 0 6 0a3 3 0 1 0-6 0',
  power: 'M12 2V12M6 5A9 9 0 1 0 18 5',
  download: 'M12 3V15M7 10L12 15L17 10M3 15V19Q3 21 5 21H19Q21 21 21 19V15',
  game: 'M7 5H17Q20 5 21 10L22 17Q22 22 18 19L15 16H9L6 19Q2 22 2 17L3 10Q4 5 7 5ZM6 11H10M8 9V13M15 12V12.2M18 9V9.2',
  pulse: 'M2 12H7L10 4L14 20L17 12H22',
  refresh: 'M21 4V10H15M3 20V14H9M4 9A9 9 0 0 1 21 10M3 14A9 9 0 0 0 20 15',
  search: 'M18 10A8 8 0 1 1 2 10A8 8 0 1 1 18 10M16 16L22 22',
  arrow: 'M6 18L18 6M7 6H18V17',
  close: 'M6 6L18 18M6 18L18 6',
  check: 'M5 12L10 17L20 6',
};
function icon(name) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  const path = document.createElementNS(svg.namespaceURI, 'path');
  path.setAttribute('d', paths[name]);
  svg.append(path);
  for (const [attr, val] of Object.entries({
    viewBox: '0 0 24 24',
    class: 'icon',
    'aria-hidden': 'true',
    fill: 'none',
    stroke: 'currentColor',
    'stroke-width': 1.85,
    'stroke-linejoin': 'round',
    'stroke-linecap': 'round',
  }))
    svg.setAttribute(attr, val);
  return svg;
}
all('[data-icon]').forEach(el => el.replaceWith(icon(el.dataset.icon)));
all('dialog').forEach(dialog => {
  const close = button('', () => dialog.close(), 'close');
  close.setAttribute('aria-label', '关闭');
  close.append(icon('close'));
  dialog.querySelector('h3').append(close);
  dialog.onclick = e => {
    if (e.target !== dialog) return;
    const rect = dialog.getBoundingClientRect();
    if (
      e.clientX < rect.left ||
      e.clientX > rect.right ||
      e.clientY < rect.top ||
      e.clientY > rect.bottom
    )
      dialog.close();
  };
});
for (const [id, label] of Object.entries(themes)) {
  const choice = button('', () => {
    setTheme(id, true);
    $('themes').close();
  });
  choice.dataset.choice = id;
  const preview = element('span', null, 'swatch');
  preview.dataset.theme = id;
  const sceneArt = document.querySelector('.art .scene.' + id);
  if (sceneArt) {
    const picture = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    picture.setAttribute('viewBox', '0 0 216 122');
    picture.setAttribute('fill', 'none');
    picture.setAttribute('aria-hidden', 'true');
    const copy = sceneArt.cloneNode(true);
    copy.removeAttribute('class');
    copy.removeAttribute('transform');
    copy.querySelector('[id]')?.removeAttribute('id');
    picture.append(copy);
    preview.append(picture);
  } else preview.append(icon(id === 'sea' ? 'pulse' : 'game'));
  choice.append(preview, element('span', label));
  $('choices').append(choice);
}
setTheme(theme);
