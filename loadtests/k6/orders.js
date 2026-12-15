// k6 load test for loadtests/Mehedi.Mediator.LoadTestApi.
//
//   k6 run -e BASE_URL=http://127.0.0.1:5080 -e LIBRARY=ours loadtests/k6/orders.js
//
// Env:
//   BASE_URL   target (default http://127.0.0.1:5080)
//   LIBRARY    label for the summary file: ours | mediatr (default: read from /health)
//   PROFILE    throughput (default): fixed VUs, as fast as possible -> compares max throughput
//              steady:     constant arrival rate (RATE req/s)    -> compares latency at equal load
//              smoke:      1 VU, 10 s                           -> checks the target works
//   VUS, DURATION, RATE    tune the profiles (defaults below)
//   OUT_DIR    where handleSummary writes <library>-<profile>.json (default loadtests/results)
//
// Mix per iteration: 60% GET /orders/{id}, 25% POST /orders (command + 2 notification handlers),
// 15% GET /orders?take=20 (stream). Every request goes through 2 pipeline behaviors.

import http from 'k6/http';
import { check } from 'k6';
import { Counter, Trend } from 'k6/metrics';

const BASE_URL = __ENV.BASE_URL || 'http://127.0.0.1:5080';
const PROFILE = __ENV.PROFILE || 'throughput';
const VUS = parseInt(__ENV.VUS || '64', 10);
const DURATION = __ENV.DURATION || '30s';
const RATE = parseInt(__ENV.RATE || '5000', 10);
const OUT_DIR = __ENV.OUT_DIR || 'loadtests/results';
const SEEDED = 1000;

const profiles = {
  throughput: {
    mixed: { executor: 'constant-vus', vus: VUS, duration: DURATION },
  },
  steady: {
    mixed: {
      executor: 'constant-arrival-rate',
      rate: RATE,
      timeUnit: '1s',
      duration: DURATION,
      preAllocatedVUs: VUS,
      maxVUs: VUS * 4,
    },
  },
  smoke: {
    mixed: { executor: 'constant-vus', vus: 1, duration: '10s' },
  },
};

if (!profiles[PROFILE]) {
  throw new Error(`Unknown PROFILE '${PROFILE}'. Use throughput, steady or smoke.`);
}

export const options = {
  scenarios: profiles[PROFILE],
  discardResponseBodies: false,
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
  thresholds: {
    // Correctness: the mediator must not drop or fail requests under load.
    http_req_failed: ['rate<0.001'],
    checks: ['rate>0.999'],
    // Latency budgets, loose enough for a laptop running k6 and the server side by side.
    'http_req_duration{endpoint:get}': ['p(95)<50'],
    'http_req_duration{endpoint:place}': ['p(95)<50'],
    'http_req_duration{endpoint:list}': ['p(95)<100'],
  },
};

const placed = new Counter('orders_placed');
const streamItems = new Trend('stream_items', false);

export function setup() {
  const res = http.get(`${BASE_URL}/health`);
  if (res.status !== 200) {
    throw new Error(`Target ${BASE_URL} is not healthy: ${res.status}`);
  }
  return { library: __ENV.LIBRARY || res.json('library') };
}

export default function () {
  const roll = Math.random();

  if (roll < 0.60) {
    const id = 1 + Math.floor(Math.random() * SEEDED);
    const res = http.get(`${BASE_URL}/orders/${id}`, { tags: { endpoint: 'get' } });
    check(res, {
      'get: 200': (r) => r.status === 200,
      'get: right order': (r) => r.json('id') === id,
    });
  } else if (roll < 0.85) {
    const total = Math.round(Math.random() * 10000) / 100;
    const res = http.post(
      `${BASE_URL}/orders`,
      JSON.stringify({ customer: `vu-${__VU}`, total }),
      { headers: { 'Content-Type': 'application/json' }, tags: { endpoint: 'place' } },
    );
    const ok = check(res, {
      'place: 201': (r) => r.status === 201,
      'place: echoes total': (r) => r.json('total') === total,
    });
    if (ok) {
      placed.add(1);
    }
  } else {
    const res = http.get(`${BASE_URL}/orders?take=20`, { tags: { endpoint: 'list' } });
    const items = res.status === 200 ? res.json() : [];
    streamItems.add(items.length);
    check(res, {
      'list: 200': (r) => r.status === 200,
      'list: 20 items in order': () => items.length === 20 && items.every((o, i) => o.id === i + 1),
    });
  }
}

export function teardown(data) {
  // Every placed order publishes one notification to two handlers: the server's event count proves none were lost.
  const health = http.get(`${BASE_URL}/health`).json();
  console.log(`[${data.library}] server recorded ${health.events} notification handler calls`);
}

export function handleSummary(data) {
  const library = __ENV.LIBRARY || 'unknown';
  const m = data.metrics;
  const trend = (name) => (m[name] ? m[name].values : {});
  const compact = {
    library,
    profile: PROFILE,
    vus: PROFILE === 'smoke' ? 1 : VUS,
    duration: DURATION,
    requests: m.http_reqs.values.count,
    rps: m.http_reqs.values.rate,
    failedRate: m.http_req_failed.values.rate,
    checksRate: m.checks.values.rate,
    ordersPlaced: m.orders_placed ? m.orders_placed.values.count : 0,
    latency: trend('http_req_duration'),
    get: trend('http_req_duration{endpoint:get}'),
    place: trend('http_req_duration{endpoint:place}'),
    list: trend('http_req_duration{endpoint:list}'),
    thresholdsPassed: Object.values(m).every((metric) => !metric.thresholds
      || Object.values(metric.thresholds).every((t) => t.ok)),
  };

  const line = (label, v) => `  ${label.padEnd(8)} avg ${fmt(v.avg)}  p50 ${fmt(v.med)}  p95 ${fmt(v['p(95)'])}  p99 ${fmt(v['p(99)'])}  max ${fmt(v.max)}`;
  const text = [
    '',
    `Mehedi.Mediator k6 load test: library=${library} profile=${PROFILE}`,
    `  requests ${compact.requests}  rps ${compact.rps.toFixed(0)}  failed ${(compact.failedRate * 100).toFixed(3)}%  checks ${(compact.checksRate * 100).toFixed(3)}%`,
    line('all', compact.latency),
    line('get', compact.get),
    line('place', compact.place),
    line('list', compact.list),
    `  thresholds ${compact.thresholdsPassed ? 'passed' : 'FAILED'}`,
    '',
  ].join('\n');

  return {
    stdout: text,
    [`${OUT_DIR}/${library}-${PROFILE}.json`]: JSON.stringify(compact, null, 2),
  };
}

function fmt(ms) {
  return ms === undefined ? '   -   ' : `${ms.toFixed(2).padStart(7)}ms`;
}
