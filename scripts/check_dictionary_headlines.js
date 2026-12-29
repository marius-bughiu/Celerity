// Run with node scripts/check_dictionary_headlines.js. Exercise the inline scripts
// in both published files without loading data.js, Chart.js or any dependencies.
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const { test } = require('node:test');
const vm = require('node:vm');

const row = (method, value, count = 100000) =>
  ({ name: `IntDictionaryBenchmark.${method}(ItemCount: ${count})`, value });
const paired = [
  row('Dictionary_Lookup', 20), row('IntDictionary_Lookup', 10),
  row('IntDictionary_Insert', 60), row('Dictionary_Insert', 20),
  row('Dictionary_Remove', 25), row('IntDictionary_Remove', 25),
];
const unrelated = ['Contains', 'Add', 'Remove'].flatMap(op => [
  { name: `IntSetBenchmark.HashSet_${op}(ItemCount: 100000)`, value: 99 },
  { name: `IntSetBenchmark.IntSet_${op}(ItemCount: 100000)`, value: 1 },
]);
const sha = 'a1b2c3d'.padEnd(40, '1');
const run = (benches, id = sha) => ({ benches, commit: { id } });
const missing = 'No paired data';

for (const file of ['web/index.html', 'web/dev/bench/index.html']) {
  const html = fs.readFileSync(file, 'utf8');
  const script = [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)]
    .find(([, source]) => source.includes('#stats .stat'))[1];
  const links = [...html.matchAll(/<a class="stat" data-op="(\w+)" href="([^"]+)">([\s\S]*?)<\/a>/g)];

  // Give the renderer just the nodes it updates, seeded from the actual cards.
  function render(...runs) {
    const commit = {};
    const cards = links.map(([, op, , body]) => {
      const value = { textContent: body.match(/class="value">([^<]+)/)[1] };
      return { dataset: { op }, querySelector: selector => selector === '.value' && value };
    });
    const document = {
      getElementById: id => id === 'stats-commit' && commit,
      querySelectorAll: selector => selector === '#stats .stat' && cards,
    };
    const window = { BENCHMARK_DATA: { entries: { 'Celerity Benchmarks': runs } } };
    vm.runInNewContext(script, { window, document });
    return { commit, values: cards.map(c => c.querySelector('.value').textContent) };
  }

  test(`${file} links each headline to the matching 100k detail`, () => {
    assert.deepEqual(links.map(([, op]) => op), ['Lookup', 'Insert', 'Remove']);
    for (const [, op, href, body] of links) {
      const target = new URL(href.replaceAll('&amp;', '&'), 'file:///' + file);
      assert.equal(target.href, `file:///web/dev/bench/detail.html?c=IntDictionary&op=${op}&n=100000`);
      assert.ok(body.includes(op));
    }
  });

  test(`${file} ignores faster unrelated rows and names the winner or tie`, () => {
    const { commit, values } = render(run([...paired, ...unrelated]));
    assert.deepEqual(values, ['IntDictionary is 2.00× faster', 'BCL Dictionary is 3.00× faster', 'Tie']);
    assert.match(commit.textContent, /a1b2c3d/);
    assert.equal(commit.href, 'https://github.com/marius-bughiu/Celerity/commit/' + sha);
  });

  test(`${file} never fills gaps from another run, size, operation or type`, () => {
    const older = run(paired, 'b'.repeat(40));
    const { commit, values } = render(older, run([
      row('Dictionary_Lookup', 20), row('IntDictionary_Lookup', 1, 1000),
      row('Dictionary_Lookup', 90, 1000), row('Other_Lookup', 1),
      row('IntDictionary_Insert', 60), row('Dictionary_Add', 90),
      row('Dictionary_Remove', 25), row('IntDictionary_Remove', 25),
    ]));
    assert.deepEqual(values, [missing, missing, 'Tie']);
    assert.match(commit.textContent, /a1b2c3d/);
    assert.deepEqual(render(older, run([])).values, [missing, missing, missing]);
    assert.deepEqual(render().values, [missing, missing, missing]);
  });

  test(`${file} distinguishes near ties and rejects invalid or ambiguous pairs`, () => {
    const { values } = render(run([
      row('Dictionary_Lookup', 10.1), row('IntDictionary_Lookup', 10),
      row('Dictionary_Insert', 20), row('IntDictionary_Insert', 0),
      row('Dictionary_Remove', 25), row('IntDictionary_Remove', 25), row('IntDictionary_Remove', 1),
    ]));
    assert.deepEqual(values, ['Near tie (within 5%)', missing, missing]);
  });
}
