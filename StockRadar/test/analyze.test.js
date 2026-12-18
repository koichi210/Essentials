// node --test test/analyze.test.js で実行する(依存なし・通信なし)
'use strict';

const test = require('node:test');
const assert = require('node:assert');
const a = require('../analyze.js');
const s = require('../server.js');

const DAY = 24 * 60 * 60;
// 2026-05-01(金) 15:30 JST から平日だけ並べた日足を作る
function makeBars(closes, volume = 1e6) {
  const bars = [];
  let t = Date.UTC(2026, 4, 1, 6, 30) / 1000;
  for (let i = 0; i < closes.length; i++) {
    while ([0, 6].includes(new Date((t + 9 * 3600) * 1000).getUTCDay())) {
      t += DAY;
    }
    const c = closes[i];
    const prev = i > 0 ? closes[i - 1] : c;
    bars.push({ t, date: a.jstDate(t), open: prev, high: Math.max(prev, c) + 5, low: Math.min(prev, c) - 5, close: c, volume });
    t += DAY;
  }
  return bars;
}

function quoteOf(extra = {}) {
  return { symbol: '1234.T', longName: 'テスト工業', regularMarketPrice: 1000, ...extra };
}

const lastSec = (bars) => bars[bars.length - 1].t + 3600;

test('呼値: 標準の刻みで切り下げ・切り上げ', () => {
  assert.strictEqual(a.tickOf(3000), 1);
  assert.strictEqual(a.tickOf(3001), 5);
  assert.strictEqual(a.floorTick(2999.6), 2999);
  assert.strictEqual(a.floorTick(3003), 3000);
  assert.strictEqual(a.ceilTick(4501), 4505);
  assert.strictEqual(a.ceilTick(4505), 4505);
  assert.strictEqual(a.floorTick(6517), 6510);
});

test('営業日の足し算は土日を飛ばす', () => {
  assert.strictEqual(a.addBusinessDays('2026-10-30', 1), '2026-11-02');
  assert.strictEqual(a.addBusinessDays('2026-10-30', 10), '2026-11-13');
});

test('移動平均・RSI・ATR', () => {
  assert.strictEqual(a.sma([1, 2, 3, 4], 2), 3.5);
  assert.strictEqual(a.sma([1, 2, 3, 4], 2, 2), 1.5);
  assert.strictEqual(a.sma([1], 2), null);
  assert.strictEqual(a.rsi(Array.from({ length: 20 }, (_, i) => 100 + i)), 100);
  const flat = makeBars(Array(20).fill(1000));
  assert.strictEqual(a.atr(flat, 14), 10);
});

test('日足の解析は値の欠けた日を捨てる', () => {
  const json = { chart: { result: [{ timestamp: [1, 2], indicators: { quote: [{ open: [1, null], high: [2, 2], low: [0, 0], close: [1.5, 1], volume: [10, 20] }] } }] } };
  const bars = a.parseChart(json);
  assert.strictEqual(bars.length, 1);
  assert.strictEqual(bars[0].close, 1.5);
  assert.deepStrictEqual(a.parseChart({}), []);
});

test('決算: 7日以内の過去と未来だけを拾い、15時以降の発表は翌営業日が反応日', () => {
  const now = Date.UTC(2026, 10, 2, 0, 0) / 1000;
  const past = Date.UTC(2026, 9, 30, 6, 30) / 1000;
  const next = Date.UTC(2026, 10, 5, 6, 30) / 1000;
  assert.deepStrictEqual(a.earningsInfo({ earningsTimestamp: past, earningsTimestampStart: next }, now), { past, next });
  assert.deepStrictEqual(a.earningsInfo({ earningsTimestamp: now + 30 * DAY }, now), { past: null, next: null });
  const bars = [{ date: '2026-10-30' }, { date: '2026-11-02' }];
  assert.strictEqual(a.reactionIndex(bars, past), 1);
  assert.strictEqual(a.reactionIndex(bars, Date.UTC(2026, 9, 30, 2, 0) / 1000), 0);
  assert.strictEqual(a.reactionIndex([{ date: '2026-10-30' }], past), -1);
});

// 100日かけて1000→1495まで上げ、最後の6日で下げて25日線に近づく
function pullbackCloses() {
  const up = Array.from({ length: 100 }, (_, i) => 1000 + i * 5);
  const down = Array.from({ length: 6 }, (_, i) => 1495 - (i + 1) * 12);
  return [...up, ...down];
}

test('短期: 上昇中の押し目を拾い、損切りは7%以内・利確は買いより上', () => {
  const bars = makeBars(pullbackCloses());
  const r = a.analyzeShort(quoteOf(), bars, lastSec(bars));
  assert.strictEqual(r.excluded, undefined);
  assert.strictEqual(r.setup, '押し目');
  assert.strictEqual(r.code, '1234');
  assert.strictEqual(a.analyzeLong({ ...quoteOf({ trailingPE: 10 }), longName: 'ＴＯＹＯ　ＴＩＲＥ' }).name, 'TOYO TIRE');
  assert.ok(r.buy.low <= r.buy.high && r.buy.high <= r.price);
  const entry = (r.buy.low + r.buy.high) / 2;
  assert.ok(r.stop < r.buy.low && r.stop >= entry * 0.93);
  assert.ok(r.target > r.buy.high);
  assert.strictEqual(r.deadline, a.addBusinessDays(bars[bars.length - 1].date, 10));
  assert.ok(r.score >= 80);
  assert.strictEqual(r.prevClose, bars[bars.length - 2].close);
});

test('短期: 決算の直前・売買代金が少ない・日足が足りないものは除外', () => {
  const bars = makeBars(pullbackCloses());
  const now = lastSec(bars);
  assert.strictEqual(a.analyzeShort(quoteOf({ earningsTimestamp: now + 3 * DAY }), bars, now).excluded, '決算発表の直前');
  const thin = makeBars(pullbackCloses(), 100);
  assert.strictEqual(a.analyzeShort(quoteOf(), thin, now).excluded, '売買代金が少ない');
  assert.strictEqual(a.analyzeShort(quoteOf(), bars.slice(-50), now).excluded, 'データ不足');
});

test('短期: カードの PER も絞り込みと同じ perOf(予想PERが正ならそれ、マイナスなら実績PER)を使う', () => {
  const bars = makeBars(pullbackCloses());
  const now = lastSec(bars);
  assert.strictEqual(a.analyzeShort(quoteOf({ forwardPE: 8, trailingPE: 12 }), bars, now).stats.per, 8);
  assert.strictEqual(a.analyzeShort(quoteOf({ forwardPE: -5, trailingPE: 12 }), bars, now).stats.per, 12);
  assert.strictEqual(a.analyzeShort(quoteOf({ forwardPE: -5, trailingPE: -3 }), bars, now).stats.per, null);
});

test('短期: 下降トレンドは点が低い', () => {
  const bars = makeBars(Array.from({ length: 100 }, (_, i) => 2000 - i * 5));
  const r = a.analyzeShort(quoteOf(), bars, lastSec(bars));
  assert.ok(r.warnings.some((w) => w.label === '下降トレンド' && w.term === 'trend'));
  assert.ok(r.score < 30);
});

test('長期: 割安・高配当は点が高く、損切りは10%下・利確は20%上(52週高値が手前ならその手前)', () => {
  const q = quoteOf({ forwardPE: 8, priceToBook: 0.7, dividendYield: 4.5, fiftyDayAverage: 980, twoHundredDayAverage: 900, fiftyTwoWeekHigh: 1500 });
  const r = a.analyzeLong(q);
  assert.ok(r.score >= 75);
  assert.strictEqual(r.setup, '高配当');
  assert.deepStrictEqual(r.buy, { low: 980, high: 1000 });
  assert.strictEqual(r.stop, a.ceilTick(990 * 0.9));
  assert.strictEqual(r.target, a.floorTick(990 * 1.2));
  assert.strictEqual(r.dividendYen, 4500);
  const capped = a.analyzeLong({ ...q, fiftyTwoWeekHigh: 1100 });
  assert.strictEqual(capped.target, a.floorTick(1100 * 0.99));
  assert.strictEqual(r.prevClose, null);
  assert.strictEqual(a.analyzeLong({ ...q, regularMarketPreviousClose: 985 }).prevClose, 985);
});

test('長期: 赤字(PER なし)は除外、200日線を大きく割ると注意が付く', () => {
  assert.strictEqual(a.analyzeLong(quoteOf({ trailingPE: -5 })).excluded, '赤字または利益のデータなし');
  const r = a.analyzeLong(quoteOf({ trailingPE: 12, twoHundredDayAverage: 1300 }));
  assert.ok(r.warnings.some((w) => w.text.includes('割安の罠')));
});

test('MACD: 下げから上げに変わった直後だけゴールデンクロス', () => {
  const vShape = [...Array.from({ length: 60 }, (_, i) => 2000 - i * 10), ...Array.from({ length: 3 }, (_, i) => 1420 + (i + 1) * 40)];
  assert.strictEqual(a.macd(vShape).goldenCross, true);
  assert.strictEqual(a.macd(Array.from({ length: 60 }, (_, i) => 1000 + i * 5)).goldenCross, false);
  assert.strictEqual(a.macd([1, 2, 3]), null);
});

test('業績の指標: ROE・配当性向・アナリスト評価', () => {
  const f = a.fundamentals({ epsTrailingTwelveMonths: 120, bookValue: 1000, dividendRate: 48, averageAnalystRating: '1.8 - Buy' });
  assert.strictEqual(Math.round(f.roe), 12);
  assert.strictEqual(Math.round(f.payout), 40);
  assert.strictEqual(f.rating, 1.8);
  const loss = a.fundamentals({ epsTrailingTwelveMonths: -5, bookValue: 1000, dividendRate: 10 });
  assert.deepStrictEqual([loss.eps, loss.roe, loss.payout, loss.rating], [-5, null, null, null]);
});

test('長期: 押しポイントは値と意味を文章で出し、用語集の id を持つ', () => {
  const r = a.analyzeLong(quoteOf({ trailingPE: 8, priceToBook: 0.7, dividendYield: 4, epsTrailingTwelveMonths: 125, bookValue: 1430, dividendRate: 40, averageAnalystRating: '2.0 - Buy' }));
  const pbr = r.reasons.find((p) => p.term === 'pbr');
  assert.strictEqual(pbr.label, 'PBR 0.7倍');
  assert.ok(pbr.text.includes('約3割安い'));
  assert.ok(r.reasons.some((p) => p.term === 'roe'));
  assert.ok(r.reasons.some((p) => p.term === 'payout' && p.label === '配当性向 32%'));
  assert.ok(r.reasons.some((p) => p.term === 'analyst'));
  assert.strictEqual(r.stats.payout, 32);
  // 稼ぐ力が弱い1倍割れは割安の罠かもしれないと出す
  const weak = a.analyzeLong(quoteOf({ trailingPE: 30, priceToBook: 0.6, epsTrailingTwelveMonths: 20, bookValue: 1000 }));
  assert.ok(weak.warnings.some((p) => p.term === 'roe' && p.text.includes('割安の罠')));
  // 利益より多く配当していると注意
  const over = a.analyzeLong(quoteOf({ trailingPE: 12, dividendYield: 5, epsTrailingTwelveMonths: 40, dividendRate: 50 }));
  assert.ok(over.warnings.some((p) => p.term === 'payout'));
});

test('短期: 赤字は減点・ROE が高ければ加点', () => {
  const bars = makeBars(pullbackCloses());
  const now = lastSec(bars);
  const plain = a.analyzeShort(quoteOf(), bars, now);
  const loss = a.analyzeShort(quoteOf({ epsTrailingTwelveMonths: -10 }), bars, now);
  const good = a.analyzeShort(quoteOf({ epsTrailingTwelveMonths: 150, bookValue: 1000 }), bars, now);
  assert.ok(loss.score < plain.score && loss.warnings.some((p) => p.term === 'eps'));
  assert.ok(good.score >= plain.score && good.reasons.some((p) => p.label === 'ROE 15%'));
  assert.ok(plain.reasons.every((p) => p.label && p.text && p.term));
});

test('クロス: いちばん新しい交差と、もうすぐ交差しそうかを出す', () => {
  // 3営業日前に下から上へ抜けた
  assert.deepStrictEqual(a.crossFromDiffs([-3, -2, -1, 1, 2, 3, 4]), { last: { kind: 'gc', daysAgo: 3 }, soon: null });
  // 抜けたあと今日また下に抜けたら、新しい方(デッドクロス)
  assert.deepStrictEqual(a.crossFromDiffs([-1, 1, 2, -1]).last, { kind: 'dc', daysAgo: 0 });
  // 差が1日1ずつ縮んで残り2 → あと2日でゴールデンクロスしそう
  assert.deepStrictEqual(a.crossFromDiffs([-6, -5, -4, -3, -2]), { last: null, soon: { kind: 'gc', inDays: 2 } });
  // 縮み方が遅いと「もうすぐ」にはしない
  assert.strictEqual(a.crossFromDiffs([-10, -9.9, -9.8, -9.7]).soon, null);
  assert.deepStrictEqual(a.crossFromDiffs([6, 5, 4, 3, 2]).soon, { kind: 'dc', inDays: 2 });

  // 日足から: 下げ続けたあと急に上げると 5日線が25日線を上抜く
  const closes = [...Array.from({ length: 60 }, (_, i) => 2000 - i * 10), ...Array.from({ length: 8 }, (_, i) => 1410 + (i + 1) * 60)];
  const c = a.crossInfo(closes, 'ma5_25');
  assert.strictEqual(c.type, 'ma5_25');
  assert.strictEqual(c.last.kind, 'gc');
  assert.ok(c.last.daysAgo < 8);
  assert.strictEqual(a.crossInfo(closes, 'macd').last.kind, 'gc');
});

test('クロスの条件: N日以内(今日を1日目)・もうすぐも含む・もうすぐだけ', () => {
  const gc2 = { last: { kind: 'gc', daysAgo: 2 }, soon: null };
  assert.strictEqual(a.matchCross(gc2, 'gc', null), true);
  assert.strictEqual(a.matchCross(gc2, 'gc', { days: 3, soon: false }), true);
  assert.strictEqual(a.matchCross(gc2, 'gc', { days: 2, soon: false }), false);
  assert.strictEqual(a.matchCross(gc2, 'dc', { days: 5, soon: true }), false);
  const soonDc = { last: { kind: 'gc', daysAgo: 15 }, soon: { kind: 'dc', inDays: 2 } };
  assert.strictEqual(a.matchCross(soonDc, 'dc', { days: 5, soon: true }), true);
  assert.strictEqual(a.matchCross(soonDc, 'dc', { days: 5, soon: false }), false);
  assert.strictEqual(a.matchCross(soonDc, 'dc', { days: null, soon: true }), true);
  // 除く: 条件に当たる銘柄は false、当たらない銘柄は true
  assert.strictEqual(a.matchCross(soonDc, 'dc', { days: 5, soon: true, not: true }), false);
  assert.strictEqual(a.matchCross(soonDc, 'dc', { days: 5, soon: false, not: true }), true);
  assert.strictEqual(a.matchCross(gc2, 'dc', { days: 20, soon: true, not: true }), true);
  const pts = a.crossPoint({ type: 'ma5_25', last: { kind: 'gc', daysAgo: 0 }, soon: null });
  assert.strictEqual(pts[0].good, true);
  assert.ok(pts[0].label.includes('5日線と25日線') && pts[0].text.startsWith('今日'));
});

test('PER・PBR の絞り込み: PER は以下、PBR は未満、値が無ければ外す', () => {
  const q = { forwardPE: 12, priceToBook: 0.9 };
  assert.strictEqual(a.matchValuation(q, { per: null, pbr: null }), true);
  assert.strictEqual(a.matchValuation(q, { per: 12, pbr: 1 }), true);
  assert.strictEqual(a.matchValuation(q, { per: 10, pbr: null }), false);
  assert.strictEqual(a.matchValuation(q, { per: null, pbr: 0.9 }), false);
  assert.strictEqual(a.matchValuation({ trailingPE: -3, priceToBook: 0.5 }, { per: 20, pbr: null }), false);
});

test('グラフ用: 表示する本数だけ切り出し、線と交差の位置を付ける', () => {
  const bars = makeBars([...Array.from({ length: 40 }, (_, i) => 2000 - i * 10), ...Array.from({ length: 10 }, (_, i) => 1610 + (i + 1) * 40)]);
  const s5 = a.chartSeries(bars, [5, 25], 30);
  assert.strictEqual(s5.bars.length, 30);
  assert.strictEqual(s5.ma[5].length, 30);
  assert.strictEqual(s5.bars[29].c, bars[49].close);
  assert.strictEqual(s5.ma[5][29], a.sma(bars.map((b) => b.close), 5));
  assert.ok(s5.crosses.some((x) => x.kind === 'gc' && x.index > 20));
  // 線を引くのに足りない前半は null
  assert.strictEqual(a.chartSeries(bars, [5, 25], 50).ma[25][0], null);
  // pc は前の足の終値(いちばん古い足は null)
  assert.strictEqual(s5.bars[0].pc, bars[19].close);
  assert.strictEqual(a.chartSeries(bars, [5, 25], 50).bars[0].pc, null);
  // t は足の始まりの時刻(分足・時足の目盛り用)
  assert.strictEqual(s5.bars[29].t, bars[49].t);
});

test('地合い: 25日線・75日線との位置で3段階', () => {
  const up = makeBars(Array.from({ length: 100 }, (_, i) => 1000 + i * 5));
  assert.strictEqual(a.analyzeMarket(up).level, 'good');
  const down = makeBars(Array.from({ length: 100 }, (_, i) => 2000 - i * 5));
  assert.strictEqual(a.analyzeMarket(down).level, 'bad');
  assert.strictEqual(a.analyzeMarket(up.slice(-10)), null);
});

test('調査の条件の検証', () => {
  const p = (q) => s.parseScan(new URLSearchParams(q));
  assert.deepStrictEqual(p('mode=long&max=700000&min=300000'), { mode: 'long', max: 700000, min: 300000, per: null, pbr: null, cross: 'ma5_25', gc: null, dc: null });
  assert.strictEqual(p('max=700000').mode, 'short');
  assert.ok(p('max=5000').error);
  assert.ok(p('max=300000&min=300000').error);
  assert.ok(p('max=abc').error);
  const f = p('max=700000&per=15&pbr=1&cross=ma25_75&gc=5&gcSoon=1&dc=soon');
  assert.deepStrictEqual([f.per, f.pbr, f.cross, f.gc, f.dc], [15, 1, 'ma25_75', { days: 5, soon: true }, { days: null, soon: true }]);
  assert.deepStrictEqual([p('max=700000').per, p('max=700000').gc, p('max=700000').cross], [null, null, 'ma5_25']);
  assert.ok(p('max=700000&per=abc').error);
  assert.ok(p('max=700000&cross=constructor').error);
  assert.ok(p('max=700000&gc=99').error);
  assert.deepStrictEqual(p('max=700000&dc=not10&dcSoon=1').dc, { days: 10, soon: true, not: true });
  assert.ok(p('max=700000&dc=not99').error);
  assert.ok(p('max=700000&dc=notx').error);
});

test('配当: 履歴から権利確定月・直近1年の合計・次の確定月', () => {
  const at = (y, m, d) => Date.UTC(y, m - 1, d) / 1000;
  const json = { chart: { result: [{ events: { dividends: {
    a: { amount: 65, date: at(2024, 12, 27) },
    b: { amount: 60, date: at(2025, 6, 27) },
    c: { amount: 60, date: at(2025, 12, 29) },
    d: { amount: 60, date: at(2026, 6, 29) },
  } } }] } };
  assert.deepStrictEqual(a.parseDividends(json, at(2026, 11, 2)), { months: [6, 12], last12: 120, next: 12 });
  assert.deepStrictEqual(a.parseDividends(json, at(2027, 1, 10)).next, 6);
  assert.deepStrictEqual(a.parseDividends({}, at(2026, 11, 2)), { months: [], last12: 0, next: null });
});

const INCENTIVE_HTML = `
<table><tbody><tr><th scope="row">権利付き最終日</th><td>2027年3月29日、2027年9月28日</td></tr>
<tr><th scope="row">単元株数</th><td>100株</td></tr><tr><th scope="row">優待の種類</th><td>買い物券・プリペイドカード</td></tr></tbody></table>
<section><header><div><h2>株主優待の内容</h2></div></header>
<div><header><div><h3>自社商品券（1,000円券）</h3></div></header><table><tbody><tr><th scope="row">200株以上</th><td>1枚</td></tr></tbody></table></div>
<div><p>上記に加え、1年以上継続保有&amp;条件*</p><table><tbody><tr><th scope="row">1,000株以上</th><td>3枚加算</td></tr></tbody></table>
<p>*6か月以上の保有でも可</p><p> </p></div></section><section><h2>人気ランキング</h2><p>継続 関係ない段落</p></section>`;

test('優待: 権利付き最終日・種類・内容・最低株数・継続保有の条件を取り出す', () => {
  const y = a.parseIncentive(INCENTIVE_HTML);
  assert.strictEqual(y.none, false);
  assert.strictEqual(y.kinds, '買い物券・プリペイドカード');
  assert.deepStrictEqual(y.lastDates, ['2027-03-29', '2027-09-28']);
  assert.deepStrictEqual(y.months, [3, 9]);
  assert.strictEqual(y.minShares, 200);
  assert.deepStrictEqual(y.lines[0], { kind: 'title', text: '自社商品券（1,000円券）' });
  assert.deepStrictEqual(y.lines[1], { kind: 'row', shares: '200株以上', text: '1枚' });
  assert.deepStrictEqual(y.continuity.lines, ['上記に加え、1年以上継続保有&条件*']);
  assert.strictEqual(y.continuity.span, '1年以上');
  // 空の段落と、内容のセクションの外(ランキング)は拾わない
  assert.ok(y.lines.every((l) => l.text || l.shares));
  assert.ok(!y.lines.some((l) => l.text.includes('関係ない')));
  assert.deepStrictEqual(a.parseIncentive('<p>株主優待情報はありません</p>'), { none: true });
  assert.strictEqual(a.parseIncentive('<html>形が違うページ</html>'), null);
});

test('短期の保有中に来る権利確定(優待は権利付き最終日、配当は月末)', () => {
  assert.deepStrictEqual(a.rightsDuring('2026-11-20', '2026-12-04', [11, 5], []), [{ kind: '配当', date: '2026-11-30' }]);
  assert.deepStrictEqual(a.rightsDuring('2026-11-02', '2026-11-16', [11, 5], []), []);
  assert.deepStrictEqual(a.rightsDuring('2027-02-15', '2027-03-01', [3], ['2027-02-24', '2027-08-26']), [{ kind: '優待', date: '2027-02-24' }]);
});

test('スナップショット: その後の値段と、利確・損切りのどちらに先に届いたか', () => {
  const bars = makeBars([1000, 1010, 1020, 1060, 1100, 1080]);
  const since = bars[1].date;
  const item = { price: 1010, target: 1090, stop: 950 };
  const c = a.compareSince(item, bars, since);
  assert.strictEqual(c.price, 1080);
  assert.strictEqual(c.date, bars[5].date);
  assert.strictEqual(c.change, 6.9);
  assert.strictEqual(c.days, 4);
  // makeBars の高値は前日と当日の終値の高い方+5。1060 の日は高値 1065 で届かず、1100 の日(高値 1105)に届く
  assert.deepStrictEqual(c.hit, { kind: 'target', date: bars[4].date });
  assert.strictEqual(c.high, 1105);
  assert.strictEqual(c.low, 1005);
  assert.deepStrictEqual(a.compareSince({ ...item, target: 1024, stop: 1006 }, bars, since).hit, { kind: 'both', date: bars[2].date });
  assert.deepStrictEqual(a.compareSince({ ...item, target: 2000, stop: 1012 }, bars, since).hit, { kind: 'stop', date: bars[2].date });
  assert.strictEqual(a.compareSince({ ...item, target: 2000 }, bars, since).hit, null);
  // 保存した日より後の足が無ければ、高値・安値は null
  assert.strictEqual(a.compareSince(item, bars, bars[5].date).high, null);
  assert.strictEqual(a.compareSince(item, [], since), null);
});

test('スナップショット: 保存できるのは調べた結果の形をしたものだけ', () => {
  const ok = { mode: 'short', at: '2026-11-04T01:00:00.000Z', items: [{ code: '7203', price: 3000, target: 3200, stop: 2900 }] };
  assert.strictEqual(s.isScanResult(ok), true);
  assert.strictEqual(s.isScanResult({ ...ok, mode: 'x' }), false);
  assert.strictEqual(s.isScanResult({ ...ok, items: [{ code: '../x', price: 1, target: 1, stop: 1 }] }), false);
  assert.strictEqual(s.isScanResult({ ...ok, items: [{ code: '7203', price: 'a', target: 1, stop: 1 }] }), false);
  assert.strictEqual(s.isScanResult(null), false);
});

// 日本時間の y-m-d h:mm を秒にする
const jst = (y, m, d, h = 0, min = 0) => Date.UTC(y, m - 1, d, h - 9, min) / 1000;

test('見張り: 取引時間は平日の 9:00〜15:50(日本時間)、今日ついた値段だけで知らせる', () => {
  // 2026-11-24 は火曜、2026-11-22 は日曜
  assert.strictEqual(a.isMarketHours(jst(2026, 11, 24, 8, 59)), false);
  assert.strictEqual(a.isMarketHours(jst(2026, 11, 24, 9, 0)), true);
  assert.strictEqual(a.isMarketHours(jst(2026, 11, 24, 15, 50)), true);
  assert.strictEqual(a.isMarketHours(jst(2026, 11, 24, 15, 51)), false);
  assert.strictEqual(a.isMarketHours(jst(2026, 11, 22, 10, 0)), false);
  const now = jst(2026, 11, 24, 9, 10);
  assert.strictEqual(a.isTodayPrice(jst(2026, 11, 24, 9, 1), now), true);
  // 朝の取引の前は前の日の終値(15:30)が返る → 知らせない
  assert.strictEqual(a.isTodayPrice(jst(2026, 11, 23, 15, 30), now), false);
  assert.strictEqual(a.isTodayPrice(jst(2026, 11, 24, 8, 0), now), false);
  assert.strictEqual(a.isTodayPrice(null, now), false);
});

test('見張り: 以上・以下はちょうどの値段も含む', () => {
  assert.strictEqual(a.watchHit({ op: 'above', price: 3000 }, 3000), true);
  assert.strictEqual(a.watchHit({ op: 'above', price: 3000 }, 2999), false);
  assert.strictEqual(a.watchHit({ op: 'below', price: 3000 }, 3000), true);
  assert.strictEqual(a.watchHit({ op: 'below', price: 3000 }, 3001), false);
  assert.strictEqual(a.watchHit({ op: 'below', price: 3000 }, NaN), false);
});

test('見張り: chart API の meta から今の値段を取り、LINE の文は1通にまとめる', () => {
  const q = a.quoteFromChart({ chart: { result: [{ meta: { regularMarketPrice: 3312, regularMarketTime: 1795156200, longName: 'Toyota Motor Corporation' } }] } });
  assert.deepStrictEqual(q, { price: 3312, time: 1795156200, name: 'Toyota Motor Corporation' });
  assert.strictEqual(a.quoteFromChart({ chart: { result: [{ meta: {} }] } }), null);
  assert.strictEqual(a.quoteFromChart({}), null);
  const text = a.watchMessage([
    { watch: { code: '7203', name: 'トヨタ自動車', op: 'below', price: 3000, note: '買い' }, price: 2998, time: jst(2026, 11, 24, 10, 15) },
    { watch: { code: '6758', name: '', op: 'above', price: 4000 }, price: 4010, time: null },
  ]);
  assert.ok(text.includes('トヨタ自動車(7203) 2,998円［買い］'));
  assert.ok(text.includes('3,000円以下になりました・11/24 10:15時点'));
  assert.ok(text.includes('・6758 4,010円'));
  assert.ok(text.includes('4,000円以上になりました'));
  assert.ok(text.includes('約20分遅れ'));
});

test('平均割れ: 月の計算と、平均に使う範囲(今月を除く直近 N×12 か月)', () => {
  assert.strictEqual(a.addMonths('2026-11', -1), '2026-10');
  assert.strictEqual(a.addMonths('2026-01', -1), '2025-12');
  assert.strictEqual(a.addMonths('2026-10', -119), '2016-11');
  assert.deepStrictEqual(a.avgWindow(10, jst(2026, 11, 22, 12)), { from: '2016-11', to: '2026-10' });
  assert.deepStrictEqual(a.avgWindow(3, jst(2026, 1, 5, 12)), { from: '2023-01', to: '2025-12' });
});

test('平均割れ: 月足は同じ月なら後の足を使い、月の順に並べる', () => {
  const json = { chart: { result: [{
    timestamp: [jst(2026, 10, 1), jst(2026, 9, 1), jst(2026, 11, 1), jst(2026, 11, 20, 15, 30), jst(2026, 8, 1)],
    indicators: { quote: [{ close: [3070, 2900.04, 3300, 3312, null] }] },
  }] } };
  assert.deepStrictEqual(a.monthlyCloses(json), [['2026-09', 2900], ['2026-10', 3070], ['2026-11', 3312]]);
  assert.deepStrictEqual(a.monthlyCloses({}), []);
});

// from から n か月分、close(i) の値の月足を作る
function makeMonths(from, n, close) {
  return Array.from({ length: n }, (_, i) => [a.addMonths(from, i), close(i)]);
}

test('平均割れ: 直近 N 年の月末終値の平均と比べ、上場して N 年たっていなければデータ不足', () => {
  const now = jst(2026, 11, 22, 12);
  // 2016-11〜2026-10 の120か月は 1000〜2190(平均 1595)。それより前の月と今月は平均に入らない
  const months = [['2016-10', 99999], ...makeMonths('2016-11', 120, (i) => 1000 + i * 10), ['2026-11', 1]];
  const avg = a.longAverage(months, 10, now);
  assert.strictEqual(avg.avg, 1595);
  assert.deepStrictEqual([avg.low, avg.high, avg.count, avg.from, avg.to], [1000, 2190, 120, '2016-11', '2026-10']);
  // 1か月の欠けは許す・2か月欠けたらデータ不足
  assert.strictEqual(a.longAverage(months.filter(([m]) => m !== '2020-05'), 10, now).count, 119);
  const short = a.longAverage(months.filter(([m]) => m !== '2020-05' && m !== '2020-06'), 10, now);
  assert.deepStrictEqual([short.short, short.count, short.need], [true, 118, 120]);
  // 7年前に上場
  const young = makeMonths('2019-11', 85, () => 500);
  assert.deepStrictEqual(a.longAverage(young, 10, now), { short: true, count: 84, need: 120, first: '2019-11' });
  assert.strictEqual(a.longAverage(young, 5, now).avg, 500);

  const q = { symbol: '1234.T', longName: 'テスト工業', regularMarketPrice: 1276, regularMarketTime: jst(2026, 11, 20, 15, 30), forwardPE: 9.04, priceToBook: 0.812, dividendYield: 3.21, marketCap: 8e10 };
  const r = a.belowAverage(q, months, 10, now);
  assert.strictEqual(r.code, '1234');
  assert.strictEqual(r.avg, 1595);
  // (1 − 1276 ÷ 1595) × 100 = 20.0
  assert.strictEqual(r.gap, 20);
  assert.strictEqual(r.cost, 127600);
  assert.strictEqual(r.priceDate, '2026-11-20');
  assert.deepStrictEqual(r.stats, { per: 9, pbr: 0.81, dividend: 3.2 });
  assert.strictEqual(a.belowAverage({ ...q, regularMarketPrice: 1700 }, months, 10, now).gap, -6.6);
  assert.deepStrictEqual(a.belowAverage(q, young, 10, now), { code: '1234', name: 'テスト工業', excluded: 'データ不足', months: 84, first: '2019-11' });
});

test('平均割れ: 対象は東証の普通株だけ(REIT・優先株・別の市場の重複を外す)と、上場日での先回りの判定', () => {
  assert.strictEqual(a.isCommonStock({ symbol: '7203.T', longName: 'トヨタ自動車', shortName: 'TOYOTA MOTOR CORP' }), true);
  assert.strictEqual(a.isCommonStock({ symbol: '130A.T', longName: 'ベリサーブ' }), true);
  assert.strictEqual(a.isCommonStock({ symbol: '8951.T', longName: '日本ビルファンド投資法人' }), false);
  assert.strictEqual(a.isCommonStock({ symbol: '3487.T', shortName: 'CRE LOGISTICS REIT INC' }), false);
  assert.strictEqual(a.isCommonStock({ symbol: '9388@F.T', longName: '資本' }), false);
  assert.strictEqual(a.isCommonStock({ symbol: '25935.T', longName: '伊藤園 優先株' }), false);
  const q = { firstTradeDateMilliseconds: Date.UTC(2019, 3, 1) };
  assert.strictEqual(a.firstMonthOf(q), '2019-04');
  assert.strictEqual(a.firstMonthOf({}), null);
  assert.strictEqual(a.listedAfter(q, '2016-11'), true);
  assert.strictEqual(a.listedAfter(q, '2019-04'), false);
  assert.strictEqual(a.listedAfter({}, '2016-11'), false);
});

test('見張りの条件の検証', () => {
  assert.deepStrictEqual(s.parseWatch({ code: '7203', op: 'below', price: '3000', name: 'トヨタ', note: '買い' }), { code: '7203', op: 'below', price: 3000, name: 'トヨタ', note: '買い' });
  assert.strictEqual(s.parseWatch({ code: '130a', op: 'above', price: 1 }).code, '130A');
  assert.ok(s.parseWatch({ code: '../x', op: 'below', price: 1 }).error);
  assert.ok(s.parseWatch({ code: '7203', op: 'constructor', price: 1 }).error);
  assert.ok(s.parseWatch({ code: '7203', op: 'below', price: 0 }).error);
  assert.ok(s.parseWatch({ code: '7203', op: 'below', price: 'abc' }).error);
  assert.ok(s.parseWatch(null).error);
  assert.strictEqual(s.parseWatch({ code: '7203', op: 'below', price: 1, note: 'x'.repeat(80) }).note.length, 40);
  assert.ok(!s.parseWatch({ code: '7203', op: 'below', price: 1, note: 'a\nb' }).note.includes('\n'));
});

test('平均割れの条件の検証', () => {
  assert.deepStrictEqual(s.parseAvgScan({}), { years: 10, per: null, pbr: null, mcap: null, budget: null, limit: null });
  assert.deepStrictEqual(s.parseAvgScan({ years: 5, per: '15', pbr: 1, mcap: 5e10, budget: { min: 300000, max: 700000 }, limit: 20 }),
    { years: 5, per: 15, pbr: 1, mcap: 5e10, budget: { min: 300000, max: 700000 }, limit: 20 });
  assert.ok(s.parseAvgScan({ years: 7 }).error);
  assert.ok(s.parseAvgScan({ per: 'abc' }).error);
  assert.ok(s.parseAvgScan({ budget: { min: 700000, max: 300000 } }).error);
  assert.ok(s.parseAvgScan({ limit: 1.5 }).error);
});

test('LINE: 応答の文からトークン・ユーザーIDを消す', () => {
  const line = require('../line.js');
  const secret = { token: 'tok123456789012345678901234', to: 'U0123456789abcdef0123456789abcdef' };
  assert.strictEqual(line.redact('bad tok123456789012345678901234 for U0123456789abcdef0123456789abcdef', secret), 'bad *** for ***');
  assert.strictEqual(line.redact(undefined, secret), '');
});

test('停止: PC の画面(127.0.0.1 / localhost)からだけ受け付ける', () => {
  assert.strictEqual(s.canShutdown('127.0.0.1:8766', 'http://127.0.0.1:8766'), true);
  assert.strictEqual(s.canShutdown('localhost:8766', 'http://localhost:8766'), true);
  assert.strictEqual(s.canShutdown('LOCALHOST:8766', 'http://localhost:8766'), true);
  assert.strictEqual(s.canShutdown('mypc.example.ts.net', 'https://mypc.example.ts.net'), false);
  assert.strictEqual(s.canShutdown('127.0.0.1:8766', 'https://evil.example.com'), false);
  assert.strictEqual(s.canShutdown('127.0.0.1:8766', undefined), false);
  assert.strictEqual(s.canShutdown(undefined, 'http://127.0.0.1:8766'), false);
});

test('覚え: 期限の切れたものだけ捨てる(分足・時足は1分、日足・週足は10分、配当と優待は12時間、検索は3分)', () => {
  const { historyCache, extrasCache, cache } = s.caches;
  const now = Date.now();
  historyCache.set('1234.T|5d|5m', { at: now - 61 * 1000, bars: [] });
  historyCache.set('1234.T|1y|1d', { at: now - 61 * 1000, bars: [] });
  historyCache.set('^N225|6mo|1d', { at: now - 11 * 60 * 1000, bars: [] });
  extrasCache.set('1234', { at: now - 60 * 60 * 1000, value: {} });
  cache.set('{"x":1}', { at: now - 4 * 60 * 1000, value: {} });
  try {
    assert.strictEqual(s.sweepCaches(now), 3);
    assert.deepStrictEqual([...historyCache.keys()], ['1234.T|1y|1d']);
    assert.deepStrictEqual([...extrasCache.keys()], ['1234']);
    assert.strictEqual(cache.size, 0);
  } finally {
    historyCache.clear();
    extrasCache.clear();
    cache.clear();
  }
});

test('画面のファイル: 変わっていなければ 304・受け取れる相手には gzip', async (t) => {
  const http = require('http');
  const zlib = require('zlib');
  const server = http.createServer((req, res) => s.handle(req, res));
  await new Promise((r) => server.listen(0, '127.0.0.1', r));
  t.after(() => server.close());
  const get = (p, headers) => new Promise((resolve, reject) => {
    http.get({ host: '127.0.0.1', port: server.address().port, path: p, headers: { Host: '127.0.0.1:8766', ...headers } }, (res) => {
      const chunks = [];
      res.on('data', (c) => chunks.push(c));
      res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body: Buffer.concat(chunks) }));
    }).on('error', reject);
  });
  const plain = await get('/app.js', {});
  assert.strictEqual(plain.status, 200);
  assert.strictEqual(plain.headers['content-encoding'], undefined);
  const gz = await get('/app.js', { 'Accept-Encoding': 'gzip, deflate, br' });
  assert.strictEqual(gz.headers['content-encoding'], 'gzip');
  assert.ok(gz.body.length < plain.body.length / 2);
  assert.ok(zlib.gunzipSync(gz.body).equals(plain.body));
  const again = await get('/app.js', { 'Accept-Encoding': 'gzip', 'If-None-Match': plain.headers.etag });
  assert.deepStrictEqual([again.status, again.body.length], [304, 0]);
  assert.strictEqual((await get('/..%5cserver.js', {})).status, 403);
  assert.strictEqual((await get('/nope.js', {})).status, 404);
});
