const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');

const source = fs.readFileSync(path.join(__dirname, '../src/Tourenplaner.CSharp.App/Views/Sections/MapHtmlDocumentBuilder.cs'), 'utf8');
const start = source.indexOf('const pad2 = value');
const end = source.indexOf('const requestFleetTrackLoad =', start);
assert(start >= 0 && end > start);

const select = { value: '', replaceChildren(...options) { this.options = options; } };
const load = {};
const messages = [];
const window = { chrome: { webview: { postMessage(message) { messages.push(message); } } } };
const warning = {};
const probe = new Function('fleetTrackVehicleEl', 'fleetTrackLoadEl', 'Option', 'document', 'window', `
  let fleetTrackProbedDate = '', fleetTrackSelectedDate, fleetTrackProbeId = 0;
  ${source.slice(start, end)}
  return date => { fleetTrackSelectedDate = date; requestFleetTrackProbe(); };
`)(select, load, function(text, value) { Object.assign(this, { text, value }); }, { getElementById: () => warning }, window);
const options = [
  { uid: 'first', name: 'Pascal' },
  { uid: 'second', name: 'Yanis' }
];

probe(new Date(2026, 11, 7));
assert.equal(messages.at(-1), 'webfleetTrackProbe:2026-12-07|1');
assert.equal(load.disabled, true);
window.gawelaSetFleetTrackProbe({ id: 1, options: [options[0]], failed: false });
assert.deepEqual(select.options.map(option => option.value), ['first']);
assert.equal(select.value, 'first');
probe(new Date(2026, 11, 8));
window.gawelaSetFleetTrackProbe({ id: 1, options: [options[0]], failed: false });
assert.equal(load.disabled, true);
window.gawelaSetFleetTrackProbe({ id: 2, options, failed: true });
assert.deepEqual(select.options.map(option => option.value), ['first', 'second']);
assert.equal(select.value, 'first');
assert.equal(warning.hidden, false);
select.value = 'second';
probe(new Date(2026, 11, 8));
window.gawelaSetFleetTrackProbe({ id: 3, options, failed: false });
assert.equal(select.value, 'second');
probe(new Date(2026, 11, 9));
window.gawelaSetFleetTrackProbe({ id: 4, options: [], failed: false });
assert.equal(select.value, '');
assert.equal(load.disabled, true);
assert.equal(select.options[0].text, 'Kein Fahrverlauf an diesem Tag');
probe(new Date(2026, 11, 9));
window.gawelaSetFleetTrackProbe({ id: 5, options: [], failed: true });
assert.equal(select.options[0].text, 'Fahrverlauf konnte nicht geprüft werden');
