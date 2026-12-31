// A picture of one thing and what it is connected to. Clicking a neighbour puts that one in the middle.

const svg = (tag, props = {}, text = '') => {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [name, value] of Object.entries(props)) node.setAttribute(name, value);
  node.textContent = text;
  return node;
};
const short = (text, length) => text.length > length ? `${text.slice(0, length - 1)}…` : text;
const same = (a, b) => a.localeCompare(b, undefined, { sensitivity: 'accent' }) === 0;

const WIDTH = 640, HEIGHT = 380, MOST = 10;

/** @param open called with the click and the name of the neighbour */
export function draw(name, facts, open) {
  const neighbours = new Map();
  for (const { subject, relation, object } of facts) {
    const other = same(subject, name) ? object : subject;
    const key = other.toLowerCase();
    if (neighbours.has(key)) neighbours.get(key).more = true;
    else if (neighbours.size < MOST) neighbours.set(key, { other, relation });
  }
  const picture = svg('svg', { viewBox: `0 0 ${WIDTH} ${HEIGHT}`, class: 'graph', role: 'img', 'aria-label': `${name} and what it is connected to. The list below says the same.` });
  const [x, y] = [WIDTH / 2, HEIGHT / 2];
  const lines = [], labels = [], nodes = [];
  [...neighbours.values()].forEach(({ other, relation, more }, at) => {
    const angle = 2 * Math.PI * (at + .5) / neighbours.size - Math.PI / 2;
    const [toX, toY] = [x + Math.cos(angle) * (WIDTH / 2 - 85), y + Math.sin(angle) * (HEIGHT / 2 - 28)];
    lines.push(svg('line', { x1: x, y1: y, x2: toX, y2: toY }));
    labels.push(svg('text', { x: x + (toX - x) * .56, y: y + (toY - y) * .56 + 4, class: 'relation' }, short(relation, 22) + (more ? ' +' : '')));
    const node = place(other, toX, toY, 'thing');
    node.addEventListener('click', event => open(event, other));
    nodes.push(node);
  });
  picture.append(...lines, ...labels, ...nodes, place(name, x, y, 'thing center'));
  return picture;
}

function place(name, x, y, kind) {
  const text = short(name, 20);
  const width = Math.max(40, text.length * 7.6 + 20);
  const node = svg('g', { class: kind });
  node.append(svg('title', {}, name), svg('rect', { x: x - width / 2, y: y - 14, width, height: 28, rx: 14 }), svg('text', { x, y: y + 4.5 }, text));
  return node;
}
