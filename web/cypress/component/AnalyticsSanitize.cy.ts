// What may reach Google: `sanitizePath` and `sanitizeUrl` (src/analytics/ga.ts). Pure functions, so no `mount`.
// A search `q` and every other query parameter is dropped (only `page` and `lang` stay); uuids and numeric segments become
// `:id`; the admin, company and one-time-token pages are never reported (null). Owner: qa-test.
import { sanitizePath, sanitizeUrl } from '../../src/analytics/ga';

const ORIGIN = 'https://fridgefork.example';
const UUID = '3f2b8c1e-9a4d-4e6b-8f01-0a1b2c3d4e5f';

describe('sanitizePath', () => {
  it('keeps a plain path as it is', () => {
    expect(sanitizePath('/en')).to.equal('/en');
    expect(sanitizePath('/bg/recipes')).to.equal('/bg/recipes');
    expect(sanitizePath('/fi/blog/how-to-use-leftovers')).to.equal('/fi/blog/how-to-use-leftovers');
  });

  it('turns a uuid segment into :id', () => {
    expect(sanitizePath(`/en/recipes/${UUID}`)).to.equal('/en/recipes/:id');
    expect(sanitizePath(`/en/recipes/${UUID.toUpperCase()}`)).to.equal('/en/recipes/:id');
  });

  it('turns a numeric segment into :id, but not a slug that merely contains digits', () => {
    expect(sanitizePath('/en/orders/12345')).to.equal('/en/orders/:id');
    expect(sanitizePath('/en/recipes/10-minute-soup')).to.equal('/en/recipes/10-minute-soup');
  });

  it('masks several ids in one path', () => {
    expect(sanitizePath(`/en/menus/${UUID}/day/3`)).to.equal('/en/menus/:id/day/:id');
  });

  [
    '/bg/admin',
    '/en/admin/users',
    '/fi/admin/audit-log',
    '/en/company',
    '/en/company/users/7',
    '/en/auth/external',
    '/bg/reset-password',
    '/fi/confirm-email',
  ].forEach((pathname) => {
    it(`never reports ${pathname}`, () => {
      expect(sanitizePath(pathname)).to.equal(null);
    });
  });

  it('does not treat a lookalike as a private page', () => {
    expect(sanitizePath('/en/administration')).to.equal('/en/administration');
    expect(sanitizePath('/en/companies')).to.equal('/en/companies');
  });
});

describe('sanitizeUrl', () => {
  it('drops the search query', () => {
    expect(sanitizeUrl(ORIGIN, '/en/recipes', '?q=secret')).to.equal(`${ORIGIN}/en/recipes`);
  });

  it('keeps page and lang, in that order of keeping, and nothing else', () => {
    const url = sanitizeUrl(ORIGIN, '/en/recipes', '?q=secret&page=2&token=abc&lang=fi&utm_source=x');
    expect(url).to.equal(`${ORIGIN}/en/recipes?page=2&lang=fi`);
    expect(url).not.to.contain('secret');
    expect(url).not.to.contain('token');
  });

  it('drops a page or lang value that is not a short plain token', () => {
    expect(sanitizeUrl(ORIGIN, '/en/recipes', '?page=a@b.com')).to.equal(`${ORIGIN}/en/recipes`);
    expect(sanitizeUrl(ORIGIN, '/en/recipes', `?lang=${'x'.repeat(40)}`)).to.equal(`${ORIGIN}/en/recipes`);
  });

  it('masks ids in the path and still drops the query', () => {
    expect(sanitizeUrl(ORIGIN, `/en/recipes/${UUID}`, '?q=chicken')).to.equal(`${ORIGIN}/en/recipes/:id`);
  });

  it('returns null for the private pages, whatever the query', () => {
    expect(sanitizeUrl(ORIGIN, '/en/admin', '')).to.equal(null);
    expect(sanitizeUrl(ORIGIN, '/en/reset-password', '?token=abc')).to.equal(null);
    expect(sanitizeUrl(ORIGIN, '/bg/confirm-email', '?uid=1&token=abc')).to.equal(null);
    expect(sanitizeUrl(ORIGIN, '/fi/auth/external', '?ticket=zzz')).to.equal(null);
  });
});
