// Draws the icon of ThixShred in the icon system of Matthix.Apps (docs/ICONS.md): palette() and resvg come from there, the motif is the one of its catalog
// (tools/icon-system/motifs/30-thix.mjs). Needs the sibling repository ../Matthix.Apps with its node_modules.   node tools/render-icon.mjs
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath, pathToFileURL } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const system = path.resolve(root, '..', 'Matthix.Apps', 'tools', 'icon-system');
const { palette } = await import(pathToFileURL(path.join(system, 'color.mjs')).href);
const { Resvg } = createRequire(path.join(system, 'render.mjs'))('@resvg/resvg-js');

const c = palette('#B0401A');
// A hard disk that goes through a shredder: above the slot it is whole, below it comes out in strips.
const strips = [[58, 34], [86, 46], [114, 28], [142, 44], [170, 32]];
const motif = `
  ${strips.map(([x, length], index) => `<rect x="${x}" y="156" width="20" height="${length + 14}" rx="6" fill="#FFFFFF" fill-opacity="${index % 2 ? 0.72 : 0.4}"/>`).join('\n  ')}
  <path d="M58 150V70Q58 44 84 44H164Q190 44 190 70V150Z" transform="translate(4 0)" fill="url(#paper)" filter="url(#lift)"/>
  <circle cx="128" cy="100" r="30" fill="none" stroke="${c.ink}" stroke-width="11"/>
  <circle cx="128" cy="100" r="8" fill="${c.ink}"/>
  <rect x="44" y="144" width="168" height="18" rx="9" fill="${c.ink}"/>`;
const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <!-- ThixShred: a hard disk that goes through a shredder. Icon system of Matthix.Apps, main colour ${c.main}. -->
  <defs>
    <linearGradient id="tile" x1="0" y1="0" x2="0.55" y2="1"><stop offset="0" stop-color="${c.top}"/><stop offset="1" stop-color="${c.bottom}"/></linearGradient>
    <linearGradient id="paper" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FFFFFF"/><stop offset="1" stop-color="${c.tint}"/></linearGradient>
    <filter id="lift" x="-25%" y="-25%" width="150%" height="160%"><feDropShadow dx="0" dy="6" stdDeviation="7" flood-color="${c.shade}" flood-opacity="0.4"/></filter>
  </defs>
  <rect x="16" y="16" width="224" height="224" rx="52" fill="url(#tile)"/>${motif}
</svg>
`;
fs.mkdirSync(path.join(root, 'branding', 'png'), { recursive: true });
fs.writeFileSync(path.join(root, 'branding', 'icon.svg'), svg);

// The glyph of the menu bar: one colour on nothing (a template image on macOS, the system colours it).
const tray = `<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <path d="M46 138V54Q46 20 80 20H176Q210 20 210 54V138" fill="none" stroke="#000000" stroke-width="20"/>
  <circle cx="128" cy="84" r="30" fill="none" stroke="#000000" stroke-width="18"/>
  <rect x="12" y="130" width="232" height="24" rx="12" fill="#000000"/>
  ${[[42, 60], [82, 82], [119, 56], [156, 80], [196, 62]].map(([x, length]) => `<rect x="${x}" y="166" width="18" height="${length}" rx="8" fill="#000000"/>`).join('')}
</svg>
`;
fs.writeFileSync(path.join(root, 'branding', 'logo-tray.svg'), tray);

const render = (source, size) => new Resvg(source, { fitTo: { mode: 'width', value: size }, background: 'rgba(0,0,0,0)' }).render().asPng();
const png = (size) => render(svg, size);
// macOS wants Apple's margin around the tile: the drawing at 824/1024
const side = (224 * 1024) / 824;
const mac = svg.replace('viewBox="0 0 256 256"', `viewBox="${-(side - 256) / 2} ${-(side - 256) / 2} ${side} ${side}"`);

function ico(sizes) {
  const images = sizes.map(png);
  const head = Buffer.alloc(6 + 16 * sizes.length);
  head.writeUInt16LE(1, 2);
  head.writeUInt16LE(sizes.length, 4);
  let offset = head.length;
  sizes.forEach((size, i) => {
    const at = 6 + 16 * i;
    head[at] = head[at + 1] = size % 256;
    head.writeUInt16LE(1, at + 4);
    head.writeUInt16LE(32, at + 6);
    head.writeUInt32LE(images[i].length, at + 8);
    head.writeUInt32LE(offset, at + 12);
    offset += images[i].length;
  });
  return Buffer.concat([head, ...images]);
}

const assets = path.join(root, 'src', 'ThixShred', 'Assets');
for (const size of [16, 32, 64, 128, 256, 512, 1024]) {
  fs.writeFileSync(path.join(root, 'branding', 'png', `thixshred-${size}.png`), png(size));
  fs.writeFileSync(path.join(root, 'branding', 'png', `thixshred-mac-${size}.png`), render(mac, size));
}
fs.writeFileSync(path.join(assets, 'logo-64.png'), png(64));
fs.writeFileSync(path.join(assets, 'logo-256.png'), png(256));
fs.writeFileSync(path.join(assets, 'thixshred.ico'), ico([16, 20, 24, 32, 40, 48, 64, 256]));
fs.writeFileSync(path.join(assets, 'tray-windows.ico'), ico([16, 20, 24, 32, 48]));
fs.writeFileSync(path.join(assets, 'tray-macos.png'), render(tray, 44));
console.log('icon drawn');
