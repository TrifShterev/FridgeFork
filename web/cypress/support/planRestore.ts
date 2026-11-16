// Puts a seeded account back on a plan through the API: the account's own id, then a SuperAdmin's role change (the
// SuperAdmin signs in with the TOTP task, see snapE2e.ts). Used by the specs that move a seeded account down (account.cy.ts
// cancels the Pro plan), so the specs after them still find the Pro account they expect. Owner: qa-test.
import { apiLogin, type Credentials } from './auth';
import { superAdminToken } from './snapE2e';

export function restorePlan(account: Credentials, role: 'pro' | 'premium' | 'user'): void {
  apiLogin(account).then((token) =>
    cy
      .request<{ id: string }>({ url: '/api/v1/me', headers: { Authorization: `Bearer ${token}` } })
      .then(({ body }) =>
        superAdminToken().then((admin) =>
          cy.request({
            method: 'PUT',
            url: `/api/v1/admin/users/${body.id}/role`,
            headers: { Authorization: `Bearer ${admin}` },
            body: { role, proExpiresAt: null },
          }),
        ),
      ),
  );
}
