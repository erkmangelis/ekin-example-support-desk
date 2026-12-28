// k6 load test for the desk: https://grafana.com/docs/k6/latest/
//   k6 run loadtest/desk.js
//   docker run --rm -i --network host grafana/k6:2.4.0 run - < loadtest/desk.js
// Settings come from environment variables (k6 run -e NAME=value, or docker run -e NAME=value):
//   BASE_URL   the API, http://localhost:8080 by default
//   VUS        concurrent virtual users, 20 by default
//   DURATION   how long to keep the load up, 30s by default
//   TOKEN      an agent's bearer access token, and
//   DESK       the desk's organization id: each iteration reads the queue, its counts and a ticket.
//              Without both, only the health check is measured.
// Turn rate limiting off for the API under test (RATE_LIMITING_ENABLED=false in compose), or the
// limit, not the API, is what gets measured. See docs/load-testing.md.
import http from 'k6/http';
import { check, group } from 'k6';

const baseUrl = __ENV.BASE_URL || 'http://localhost:8080';
const auth = __ENV.TOKEN && __ENV.DESK ? { Authorization: `Bearer ${__ENV.TOKEN}`, 'X-Organization-Id': __ENV.DESK } : null;
const headers = { ...(auth || {}) };

export const options = {
  scenarios: {
    desk: {
      executor: 'constant-vus',
      vus: Number(__ENV.VUS || 20),
      duration: __ENV.DURATION || '30s',
    },
  },
  // The run fails when these are not met, so CI fails on a regression.
  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: ['p(95)<500'],
    checks: ['rate>0.99'],
  },
};

export function setup() {
  const ready = http.get(`${baseUrl}/health/ready`);
  if (ready.status !== 200) {
    throw new Error(`${baseUrl}/health/ready answered ${ready.status}; start the API first.`);
  }
  if (!auth) {
    console.warn('No TOKEN and DESK: measuring the health check only.');
  }
}

export default function () {
  if (!auth) {
    check(http.get(`${baseUrl}/health/ready`), { 'ready answers 200': (r) => r.status === 200 });
    return;
  }

  group('read the queue and a ticket', () => {
    const list = http.get(`${baseUrl}/v1/tickets?status=active`, { headers, tags: { name: 'GET /v1/tickets' } });
    check(list, { 'queue answers 200': (r) => r.status === 200 });
    const counts = http.get(`${baseUrl}/v1/tickets/counts`, { headers, tags: { name: 'GET /v1/tickets/counts' } });
    check(counts, { 'counts answer 200': (r) => r.status === 200 });
    const first = list.status === 200 ? list.json('items.0.number') : null;
    if (first) {
      const ticket = http.get(`${baseUrl}/v1/tickets/${first}`, { headers, tags: { name: 'GET /v1/tickets/{number}' } });
      check(ticket, { 'ticket answers 200': (r) => r.status === 200 });
    }
  });
}
