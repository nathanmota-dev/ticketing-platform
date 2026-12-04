// Buyers at the same time: VUS logged-in users go through the write path of a purchase in a loop, with no pause:
// reserve 1 general admission ticket of the buyers event, read the booking, cancel it (which frees the ticket, so the
// stock never runs out). Run at growing VUS (run.sh does 25 to 400) to find how many buyers at once PostgreSQL
// sustains before the latency climbs: the N of the virtual waiting queue (WaitingQueue:MaxActiveBuyers).
//
// Paying goes through Stripe, so it isn't part of the loop. The API replicas must run with a high
// RESERVE_PERMIT_LIMIT: here one user reserves many times a minute, which the per-user limit (5) would block.
import http from 'k6/http';
import { check } from 'k6';
import { Counter } from 'k6/metrics';
import { BASE, common, json, loginCustomers, seed, summary, useSession } from './lib.js';

const VUS = Number(__ENV.VUS || 100);
const unexpected = new Counter('unexpected_responses');

export const options = {
    ...common,
    scenarios: {
        buyers: { executor: 'constant-vus', vus: VUS, duration: __ENV.DURATION || '30s' },
    },
    thresholds: {
        unexpected_responses: ['count==0'],
        'http_req_duration{name:reserve}': ['max>=0'],
        'http_req_duration{name:booking}': ['max>=0'],
        'http_req_duration{name:cancel}': ['max>=0'],
    },
};

export function setup() {
    return { tokens: loginCustomers(VUS) };
}

export default function (data) {
    useSession(data.tokens[__VU - 1]);
    const { eventId, sectionId } = seed.buyers;

    const reserve = http.post(`${BASE}/api/bookings`,
        JSON.stringify({ eventId, generalAdmission: [{ sectionId, quantity: 1 }] }), { ...json, tags: { name: 'reserve' } });
    if (!check(reserve, { 'reserve 201': (r) => r.status === 201 })) {
        unexpected.add(1);
        console.warn(`reserve: ${reserve.status} ${reserve.body}`);
        return;
    }

    const id = reserve.json('id');
    const booking = http.get(`${BASE}/api/bookings/${id}`, { tags: { name: 'booking' } });
    const cancel = http.post(`${BASE}/api/bookings/${id}/cancel`, null, { tags: { name: 'cancel' } });
    if (!check(booking, { 'booking 200': (r) => r.status === 200 }) | !check(cancel, { 'cancel 200': (r) => r.status === 200 })) {
        unexpected.add(1);
        console.warn(`booking: ${booking.status}, cancel: ${cancel.status} ${cancel.body}`);
    }
}

export function handleSummary(data) {
    return summary(__ENV.NAME || `buyers-${VUS}`, data);
}
