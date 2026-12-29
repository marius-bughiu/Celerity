// Run with node scripts/check_dictionary_headlines.js. Exercise the inline scripts
// on the two landing pages and their destination without loading data.js or Chart.js.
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
const run = (benches, id = sha) => ({
  benches, date: id === sha ? '2026-03-02' : '2026-03-01',
  commit: { id, url: 'https://github.com/marius-bughiu/Celerity/commit/' + id, message: 'Synthetic run' },
});
const missing = 'No paired data';
const older = run(paired, 'b'.repeat(40));
const detail = fs.readFileSync('web/dev/bench/detail.html', 'utf8').match(/<script>([\s\S]*?)<\/script>/)[1];

// Run the entire destination script. Capture the chart input, table rows and
// toggle handlers so a correct ratio alone cannot conceal the wrong measurements.
function openDetail(href, ...runs) {
  const nodes = {};
  function element() {
    return {
      children: [], dataset: {}, classList: { toggle() {} },
      get innerHTML() { return this.html; },
      set innerHTML(html) { this.html = html; this.children = []; },
      getContext() {}, addEventListener(event, handler) { this[event] = handler; },
      appendChild(child) { this.children.push(child); },
    };
  }
  const node = id => nodes[id] ??= element();
  const document = {
    createElement: element, getElementById: node, querySelector: node,
    querySelectorAll: selector => selector === '#n-toggle button' ? node('n-toggle').children : [],
  };
  const window = { location: { href }, BENCHMARK_DATA: { entries: { 'Celerity Benchmarks': runs } } };
  const history = { replaceState(_, title, url) { window.location.href = url; } };
  function Chart(ctx, config) {
    nodes.chart = config;
    this.destroy = () => { nodes.chart = null; };
  }
  vm.runInNewContext(detail, { document, window, history, Chart, URL });
  return nodes;
}

const lookup = 'file:///web/dev/bench/detail.html?c=IntDictionary&op=Lookup&n=100000';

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
    const runs = [older, run([
      ...paired, ...unrelated, row('Other_Lookup', 1), row('HashSet_Remove', 2),
      null, { name: [paired[0].name], value: 1 },
    ])];
    const { values, commit } = render(...runs);
    for (const [i, [, op, href, body]] of links.entries()) {
      const target = new URL(href.replaceAll('&amp;', '&'), 'file:///' + file);
      assert.equal(target.href, `file:///web/dev/bench/detail.html?c=IntDictionary&op=${op}&n=100000`);
      assert.ok(body.includes(op));
      const page = openDetail(target.href, ...runs);
      assert.equal(page['op-label'].textContent, op);
      assert.equal(page['big-ratio'].innerHTML, values[i]);
      assert.ok(page['footer-build'].innerHTML.includes(commit.href));
      assert.ok(page['#measurements tbody'].children[0].innerHTML.includes(values[i]));
    }
  });

  test(`${file} ignores faster unrelated rows and names the winner or tie`, () => {
    const { commit, values } = render(run([...paired, ...unrelated]));
    assert.deepEqual(values, ['IntDictionary is 2.00× faster', 'BCL Dictionary is 3.00× faster', 'Tie']);
    assert.match(commit.textContent, /a1b2c3d/);
    assert.equal(commit.href, 'https://github.com/marius-bughiu/Celerity/commit/' + sha);
  });

  test(`${file} never fills gaps from another run, size, operation or type`, () => {
    const { commit, values } = render(older, run([
      row('Dictionary_Lookup', 20), row('IntDictionary_Lookup', 1, 1000),
      row('Dictionary_Lookup', 90, 1000), row('Other_Lookup', 1),
      row('IntDictionary_Insert', 60), row('Dictionary_Add', 90),
      row('Dictionary_Remove', 25), row('IntDictionary_Remove', 25),
    ]));
    assert.deepEqual(values, [missing, missing, 'Tie']);
    assert.match(commit.textContent, /a1b2c3d/);
    for (const latest of [run([]), run({}), null]) {
      assert.deepEqual(render(older, latest).values, [missing, missing, missing]);
    }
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

  test(`${file} agrees with the destination at both cutoffs and rejects non-finite ratios`, () => {
    const latest = run([
      row('Dictionary_Lookup', 105), row('IntDictionary_Lookup', 100),
      row('Dictionary_Insert', 95), row('IntDictionary_Insert', 100),
      row('Dictionary_Remove', Number.MAX_VALUE), row('IntDictionary_Remove', 0.1),
    ]);
    const { values } = render(latest);
    assert.deepEqual(values, ['IntDictionary is 1.05× faster', 'BCL Dictionary is 1.05× faster', missing]);
    for (const [i, [, op]] of links.entries()) {
      assert.equal(openDetail(lookup.replace('Lookup', op), latest)['big-ratio'].innerHTML, values[i]);
    }
  });
}

test('the latest run alone supplies the summary and commit, even if it is empty', () => {
  for (const benches of [[], [row('IntDictionary_Lookup', 33)], undefined, {}]) {
    const page = openDetail(lookup, older, run(benches));
    assert.equal(page['big-ratio'].innerHTML, missing);
    assert.equal(page['bcl-num'].textContent, '—');
    assert.match(page['footer-build'].innerHTML, /a1b2c3d/);
    assert.deepEqual([...page.chart.data.datasets[0].data], [20, null]);
    assert.deepEqual([...page.chart.data.datasets[1].data], [10, benches?.length ? 33 : null]);
  }
});

test('a stale pair stays in history, even with a complete latest 1k run', () => {
  const page = openDetail(lookup, older, run([
    row('Dictionary_Lookup', 35), row('Other_Lookup', 1), row('IntDictionary_LookupMissing', 2),
    row('Dictionary_Lookup', 30, 1000), row('IntDictionary_Lookup', 10, 1000),
    row('IntDictionary_Lookup', 1, '0100000'),
  ]));
  assert.equal(page['big-ratio'].innerHTML, missing);
  assert.equal(page['cel-num'].textContent, '—');
  assert.match(page['footer-build'].innerHTML, /a1b2c3d/);
  const [latest, previous] = page['#measurements tbody'].children;
  assert.ok(latest.innerHTML.includes(missing));
  assert.match(previous.innerHTML, /bbbbbbb.*IntDictionary is 2.00× faster/);
  const [bcl, cel] = page.chart.data.datasets;
  assert.deepEqual([...bcl.data], [20, 35]);
  assert.deepEqual([...cel.data], [10, null]);
  const [small, large] = page['n-toggle'].children;
  small.click();
  assert.equal(page['big-ratio'].innerHTML, 'IntDictionary is 3.00× faster');
  large.click();
  assert.equal(page['big-ratio'].innerHTML, missing);
});

test('duplicate or invalid arms are gaps, including in the middle of history', () => {
  const invalid = [0, -1, null, NaN, Infinity, '5'];
  const runs = invalid.map(value => run([row('Dictionary_Lookup', value), row('IntDictionary_Lookup', 9)]));
  const page = openDetail(lookup, older, ...runs, run([
    row('Dictionary_Lookup', 7), row('IntDictionary_Lookup', 8), row('IntDictionary_Lookup', 8),
  ]), run([row('Dictionary_Lookup', 0), ...paired, row('Dictionary_Lookup', 60)]));
  const [bcl, cel] = page.chart.data.datasets;
  assert.deepEqual([...bcl.data], [20, ...invalid.map(() => null), 7, null]);
  assert.deepEqual([...cel.data], [10, ...invalid.map(() => 9), null, 10]);
  assert.equal(bcl.spanGaps, false);
  assert.equal(cel.spanGaps, false);
  assert.equal(page['big-ratio'].innerHTML, missing);
  assert.equal(page['bcl-num'].textContent, '—');
  assert.doesNotMatch(page['#measurements tbody'].children[0].innerHTML, /faster|slower|NaN|Infinity/);
});

test('an empty selected size can be toggled to and from a near tie', () => {
  const page = openDetail(lookup, run([row('Dictionary_Lookup', 10.1), row('IntDictionary_Lookup', 10)]));
  const [small, large] = page['n-toggle'].children;
  small.click();
  assert.equal(page['big-ratio'].innerHTML, missing);
  assert.equal(page.chart, null);
  assert.equal(page['#measurements tbody'].children.length, 0);
  large.click();
  assert.equal(page['big-ratio'].innerHTML, 'Near tie (within 5%)');
  assert.equal(page.chart.data.datasets[0].data[0], 10.1);
});

test('a different historical scale does not round the latest readings down to zero', () => {
  const slow = run([row('Dictionary_Lookup', 2e6), row('IntDictionary_Lookup', 1e6)]);
  const page = openDetail(lookup, slow, run([row('Dictionary_Lookup', 100), row('IntDictionary_Lookup', 99.5)]));
  assert.equal(page['y-unit-label'].textContent, 'ms');
  assert.equal(page['cel-num'].textContent, '99.5 ns');
  assert.match(page['#measurements tbody'].children[0].innerHTML, /100 ns.*99\.5 ns/);
  assert.deepEqual([...page.chart.data.datasets[0].data], [2, 0.0001]);
  const tooltip = page.chart.options.plugins.tooltip.callbacks;
  assert.equal(tooltip.label({ dataIndex: 1, dataset: page.chart.data.datasets[1] }), 'Celerity: 99.5 ns');
});

test('missing metadata cannot borrow or invent a source commit', () => {
  const page = openDetail(lookup, older, { benches: [] });
  assert.equal(page['big-ratio'].innerHTML, missing);
  assert.equal(page['footer-build'].innerHTML, 'Commit unavailable');
  assert.equal(openDetail(lookup)['big-ratio'].innerHTML, missing);
  assert.equal(openDetail(lookup, older, null)['big-ratio'].innerHTML, missing);
  const partial = openDetail(lookup, { benches: paired, commit: { id: sha } });
  assert.ok(partial['footer-build'].innerHTML.includes(run([]).commit.url));
  assert.doesNotMatch(partial['#measurements tbody'].children[0].innerHTML, /undefined|Invalid Date/);
});

test('an unparameterized specialist keeps its original last-pair summary and route', () => {
  const page = openDetail('file:///web/dev/bench/detail.html?c=EnumMap&op=Lookup', run([
    { name: 'EnumMapBenchmark.Dictionary_Lookup', value: 40 },
    { name: 'EnumMapBenchmark.EnumMap_Lookup', value: 10 },
  ]), run([]));
  assert.match(page['big-ratio'].innerHTML, /4\.00.*faster/);
  assert.equal(page['n-label'].textContent, 'no item-count sweep');
  assert.deepEqual([...page.chart.data.datasets[1].data], [10, null]);
});
