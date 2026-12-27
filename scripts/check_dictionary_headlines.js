#!/usr/bin/env node
// Run from the repository root with node scripts/check_dictionary_headlines.js.
// Pages copies three standalone HTML files. Exercise both shipped headline scripts
// with synthetic BenchmarkDotNet rows, without a network or a benchmark run.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');

const operations = ['Lookup', 'Insert', 'Remove'];
const row = (arm, op, value, n = 100000) =>
  ({ name: 'IntDictionaryBenchmark.' + arm + '_' + op + '(ItemCount: ' + n + ')', value, unit: 'ns' });
const rows = [
  row('Dictionary', 'Lookup', 200), row('IntDictionary', 'Lookup', 100),
  row('Dictionary', 'Insert', 100), row('IntDictionary', 'Insert', 150),
  row('Dictionary', 'Remove', 120), row('IntDictionary', 'Remove', 120),
  row('Dictionary', 'Lookup', 900, 1000), row('IntDictionary', 'Lookup', 1, 1000),
  { name: 'SparseSetBenchmark.HashSet_Contains(ItemCount: 100000)', value: 500, unit: 'ns' },
  { name: 'SparseSetBenchmark.SparseSet_Contains(ItemCount: 100000)', value: 1, unit: 'ns' }
];

let firstScript;
for (const file of ['web/index.html', 'web/dev/bench/index.html']) {
  const html = fs.readFileSync(file, 'utf8');
  const script = html.match(/<script id="dictionary-headlines">([\s\S]*?)<\/script>/);
  assert.ok(script, file);
  if (firstScript) assert.equal(script[1], firstScript, 'Keep the two standalone scripts in sync.');
  firstScript = script[1];

  function render(benches, sha = 'a'.repeat(40)) {
    const source = {};
    const cards = operations.map(op => {
      const fields = { '.value': { textContent: 'Unavailable' }, '.outcome': {} };
      return { dataset: { op }, querySelector: key => fields[key] };
    });
    const document = {
      getElementById(id) { assert.equal(id, 'benchmark-source'); return source; },
      querySelectorAll(selector) { assert.equal(selector, '#stats .stat'); return cards; }
    };
    const runs = [
      { commit: { id: 'b'.repeat(40) }, benches: rows },
      { commit: { id: sha }, benches }
    ];
    const window = { BENCHMARK_DATA: { entries: { 'Celerity Benchmarks': runs } } };
    vm.runInNewContext(script[1], { document, window });
    if (sha.length === 40) assert.equal(source.href,
      'https://github.com/marius-bughiu/Celerity/blob/' + sha + '/src/Celerity.Benchmarks/IntDictionaryBenchmark.cs');
    return cards.map(card => [card.querySelector('.value').textContent, card.querySelector('.outcome').textContent]);
  }

  assert.deepEqual(render(rows), [
    ['2.00×', 'IntDictionary faster'], ['1.50×', 'Dictionary faster'], ['1.00×', 'Equal time']
  ]);
  assert.deepEqual(render([row('IntDictionary', 'Remove', 103), row('Dictionary', 'Remove', 100)])[2],
    ['1.03×', 'Dictionary faster']);
  assert.deepEqual(render([row('IntDictionary', 'Remove', 100), row('Dictionary', 'Remove', 100.1)])[2],
    ['<1.01×', 'IntDictionary faster']);
  assert.ok(render([]).every(([value]) => value === 'Unavailable'));
  const missing = rows.slice(1);
  for (const extra of [
    [], [row('Other', 'Lookup', 300)], [row('Dictionary', 'Lookup', 90, 10000)],
    [row('Dictionary', 'Lookup', 0)], [row('Dictionary', 'Lookup', NaN)],
    [{ ...rows[0], unit: 'ms' }], [rows[0], rows[0]]
  ]) {
    const result = render(missing.concat(extra));
    assert.equal(result[0][0], 'Unavailable');
    assert.equal(result[1][0], '1.50×');
  }
  assert.ok(render(rows, 'unknown').every(([value]) => value === 'Unavailable'));

  for (const op of operations) {
    const url = html.match(new RegExp('data-op="' + op + '" href="([^"]+)"'));
    assert.ok(url, op);
    const target = new URL(url[1].replaceAll('&amp;', '&'), 'https://example.test/' + file);
    assert.equal(target.href, 'https://example.test/web/dev/bench/detail.html?c=IntDictionary&op=' + op + '&n=100000');
  }
  console.log(file + ' dictionary pairs, direction, missing rows and detail links OK');
}
