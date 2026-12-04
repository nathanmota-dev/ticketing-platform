// Shared by the load test scripts: the target, the seed data, logging in, and the summary each run writes.
import http from 'k6/http';

// From inside the Docker network (the k6 service of docker-compose.yml), the edge is the nginx container.
export const BASE = __ENV.BASE_URL || 'https://nginx';

// What seed.sh created (.data/seed.json), passed by run.sh in SEED_JSON. The customers' emails follow a pattern.
export const seed = JSON.parse(__ENV.SEED_JSON || '{}');
seed.customers = Array.from({ length: seed.customerCount || 0 }, (_, i) => `load.customer.${i}.${seed.stamp}@example.com`);

const SESSION_COOKIE = 'ticketing.session';

// Options every script shares: the edge's certificate is self-signed, and the summary shows the percentiles we report.
export const common = {
    insecureSkipTLSVerify: true,
    summaryTrendStats: ['avg', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
    setupTimeout: '5m',
};

// Logs in the first `count` seeded customers, 50 at a time (each login is one BCrypt check on the API), and returns
// their session cookies. Runs in setup(), so the logins don't count in the measured part of the test.
export function loginCustomers(count) {
    if (count > seed.customers.length) {
        throw new Error(`the seed has ${seed.customers.length} customers, ${count} needed (CUSTOMERS=${count} seed.sh)`);
    }

    const tokens = [];
    for (let start = 0; start < count; start += 50) {
        const requests = seed.customers.slice(start, Math.min(start + 50, count)).map((email) => ({
            method: 'POST',
            url: `${BASE}/api/auth/login`,
            body: JSON.stringify({ email, password: seed.password }),
            params: { headers: { 'Content-Type': 'application/json' }, tags: { name: 'login' } },
        }));
        for (const res of http.batch(requests)) {
            const cookie = res.cookies[SESSION_COOKIE];
            if (res.status !== 200 || !cookie) {
                throw new Error(`login failed: ${res.status} ${res.body}`);
            }
            tokens.push(cookie[0].value);
        }
    }
    return tokens;
}

// Logs this VU in with a session from setup(). k6 clears the cookies at every iteration, so call it in each one.
export function useSession(token) {
    http.cookieJar().set(BASE, SESSION_COOKIE, token, { path: '/', secure: true });
}

export const json = { headers: { 'Content-Type': 'application/json' } };

export function pick(list) {
    return list[Math.floor(Math.random() * list.length)];
}

// handleSummary: a few lines on stdout, and the full k6 summary as JSON in /results/<name>.json, which run.sh copies
// to .data/results.
export function summary(name, data) {
    const m = data.metrics;
    const fmt = (v) => (v === undefined ? '-' : Math.round(v * 10) / 10);
    const trend = (metric) =>
        metric ? `med ${fmt(metric.values.med)} ms, p95 ${fmt(metric.values['p(95)'])} ms, p99 ${fmt(metric.values['p(99)'])} ms` : '-';

    const lines = [`\n== ${name} ==`];
    lines.push(`requests: ${m.http_reqs.values.count} (${fmt(m.http_reqs.values.rate)}/s), ` +
        `failed: ${fmt((m.http_req_failed?.values.rate ?? 0) * 100)}%`);
    for (const key of Object.keys(m).sort()) {
        const tagged = key.match(/^http_req_duration\{name:(.+)\}$/);
        if (tagged) lines.push(`  ${tagged[1]}: ${trend(m[key])}`);
        else if (m[key].type === 'counter' && !key.startsWith('http_') && !key.startsWith('data_') &&
            !key.startsWith('iterations')) lines.push(`  ${key}: ${m[key].values.count}`);
    }
    if (m.iterations) lines.push(`iterations: ${m.iterations.values.count} (${fmt(m.iterations.values.rate)}/s)`);

    return {
        stdout: lines.join('\n') + '\n',
        [`/results/${name}.json`]: JSON.stringify(data, null, 2),
    };
}
