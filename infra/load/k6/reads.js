// Read peak: the event list and the event page, read by anonymous users with no pause, as when the sale is announced.
//
//   VUS (200) virtual users, each requesting the list (random city and category) and then a random event of the
//   catalog, in a loop, for DURATION (60s).
//   BYPASS_EDGE=1 asks for the same routes with a trailing slash (/api/events/, /api/events/{id}/). ASP.NET Core
//   routes them the same, but they fall outside nginx's cached location, so every request reaches the API: the
//   numbers without the CDN. (A unique query string per request would also miss, but each one takes a key of the
//   cache zone, and once it's full nginx answers 500: see Docs/teste-de-carga.md.) With or without the event cache in
//   Redis depends on how the API replicas were started (FEATURES_CACHE). See infra/load/run.sh.
import http from 'k6/http';
import { check } from 'k6';
import { Counter } from 'k6/metrics';
import { BASE, common, pick, seed, summary } from './lib.js';

const NAME = __ENV.NAME || 'reads';
const bypassEdge = __ENV.BYPASS_EDGE === '1';
const edgeHits = new Counter('edge_cache_hits');
const edgeMisses = new Counter('edge_cache_misses');

export const options = {
    ...common,
    scenarios: {
        reads: { executor: 'constant-vus', vus: Number(__ENV.VUS || 200), duration: __ENV.DURATION || '60s' },
    },
    thresholds: {
        http_req_failed: ['rate<0.01'],
        // Always true: they're here so the summary breaks the duration down by request.
        'http_req_duration{name:list}': ['max>=0'],
        'http_req_duration{name:details}': ['max>=0'],
    },
};

const slash = bypassEdge ? '/' : '';

function countCache(res) {
    const status = res.headers['X-Cache-Status'];
    if (status === 'HIT') edgeHits.add(1);
    else edgeMisses.add(1);
}

export default function () {
    const query = [
        `city=${encodeURIComponent(pick(seed.catalog.cities))}`,
        `category=${pick(seed.catalog.categories)}`,
        'pageSize=20',
    ].join('&');
    const list = http.get(`${BASE}/api/events${slash}?${query}`, { tags: { name: 'list' } });
    check(list, { 'list 200': (r) => r.status === 200 });
    countCache(list);

    const details = http.get(`${BASE}/api/events/${pick(seed.catalog.events)}${slash}`, { tags: { name: 'details' } });
    check(details, { 'details 200': (r) => r.status === 200 });
    countCache(details);
}

export function handleSummary(data) {
    return summary(NAME, data);
}
