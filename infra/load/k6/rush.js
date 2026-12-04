// Opening of sales: USERS (1,000) logged-in users open the seat map of the rush event at the same moment and each
// tries to reserve 2 seats. The first try goes for the best seats still free (the first 40 of the map), as everyone
// wants the same ones. A user who loses the race (409) reloads the map and takes any 2 free seats, up to 5 tries in
// all (the API's reserve limit per user is 5 a minute). Users want more seats (2,000) than there are (500 by default),
// so the event sells out.
//
// What it shows: how long the sale takes, how fast the API answers the reserve under contention, and, checked by
// run.sh in PostgreSQL afterwards, that no seat was sold twice.
import http from 'k6/http';
import { check } from 'k6';
import { Counter } from 'k6/metrics';
import { BASE, common, json, loginCustomers, seed, summary, useSession } from './lib.js';

const USERS = Number(__ENV.USERS || 1000);
const SEATS_PER_BOOKING = 2;
const MAX_ATTEMPTS = 5;
const BEST_SEATS = 40;

const bookings = new Counter('bookings_created');
const ticketsReserved = new Counter('tickets_reserved');
const conflicts = new Counter('reserve_conflicts');
const rateLimited = new Counter('reserve_rate_limited');
const unexpected = new Counter('unexpected_responses');
const soldOut = new Counter('users_found_sold_out');
const gaveUp = new Counter('users_gave_up');

export const options = {
    ...common,
    scenarios: {
        rush: { executor: 'per-vu-iterations', vus: USERS, iterations: 1, maxDuration: '5m' },
    },
    // A 409 (someone else got the seat) is an expected answer in a rush, not a failure.
    thresholds: {
        unexpected_responses: ['count==0'],
        'http_req_duration{name:seatmap}': ['max>=0'],
        'http_req_duration{name:reserve}': ['max>=0'],
    },
};

export function setup() {
    return { tokens: loginCustomers(USERS) };
}

export default function (data) {
    http.setResponseCallback(http.expectedStatuses(200, 201, 409));
    useSession(data.tokens[__VU - 1]);
    const { eventId, sectionId } = seed.rush;

    for (let attempt = 1; attempt <= MAX_ATTEMPTS; attempt++) {
        const map = http.get(`${BASE}/api/events/${eventId}/tickets/sections/${sectionId}`, { tags: { name: 'seatmap' } });
        if (!check(map, { 'seat map 200': (r) => r.status === 200 })) {
            unexpected.add(1);
            return;
        }

        const free = map.json('seats').filter((s) => s.status === 'available');
        if (free.length < SEATS_PER_BOOKING) {
            soldOut.add(1);
            return;
        }

        const best = attempt === 1 ? free.slice(0, BEST_SEATS) : free;
        const chosen = [];
        while (chosen.length < SEATS_PER_BOOKING) {
            const seat = best[Math.floor(Math.random() * best.length)];
            if (!chosen.includes(seat.ticketId)) chosen.push(seat.ticketId);
        }

        const res = http.post(`${BASE}/api/bookings`, JSON.stringify({ eventId, ticketIds: chosen }),
            { ...json, tags: { name: 'reserve' } });
        if (res.status === 201) {
            bookings.add(1);
            ticketsReserved.add(SEATS_PER_BOOKING);
            return;
        }
        if (res.status === 409) {
            conflicts.add(1);
            continue;
        }
        if (res.status === 429) {
            rateLimited.add(1);
            return;
        }
        unexpected.add(1);
        console.warn(`reserve: ${res.status} ${res.body}`);
        return;
    }
    // Lost the race MAX_ATTEMPTS times: the per-user limit wouldn't let a sixth reserve through within the minute.
    gaveUp.add(1);
}

export function handleSummary(data) {
    return summary(__ENV.NAME || 'rush', data);
}
