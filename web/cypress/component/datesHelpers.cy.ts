// lib/dates: the calendar-date helpers behind the fridge's best-before dates. Pure functions, no mount: local time, yyyy-MM-dd
// in and out, the date shown in the UI language (bg, en, fi), and the expired test. Owner: qa-test.
import { formatIsoDate, inYearsIso, isBeforeToday, toIsoDate, todayIso } from '../../src/lib/dates';
import { LANGS } from '../support/i18n';

describe('lib/dates: calendar dates for the fridge', () => {
  it('toIsoDate writes yyyy-MM-dd with zero-padded month and day, in local time', () => {
    expect(toIsoDate(new Date(2027, 0, 5))).to.equal('2027-01-05');
    expect(toIsoDate(new Date(2027, 10, 30, 23, 59))).to.equal('2027-11-30');
  });

  it('todayIso is the local calendar date of now', () => {
    const now = new Date();
    const expected = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`;
    expect(todayIso()).to.equal(expected);
  });

  it('inYearsIso is today plus whole years', () => {
    const now = new Date();
    expect(inYearsIso(10).slice(0, 4)).to.equal(String(now.getFullYear() + 10));
    expect(inYearsIso(0)).to.equal(todayIso());
  });

  LANGS.forEach((lang) => {
    it(`formatIsoDate shows the date in ${lang} (medium style, the browser's own rules)`, () => {
      const expected = new Intl.DateTimeFormat(lang, { dateStyle: 'medium' }).format(new Date(2026, 10, 15));
      expect(formatIsoDate(lang, '2026-11-15')).to.equal(expected);
      expect(formatIsoDate(lang, '2026-11-15')).to.contain('2026');
      expect(formatIsoDate(lang, '2026-11-15')).to.contain('15');
    });
  });

  it('formatIsoDate writes English months as words', () => {
    expect(formatIsoDate('en', '2026-11-15')).to.match(/Nov/);
  });

  it('an unreadable date formats to an empty string instead of "Invalid Date"', () => {
    expect(formatIsoDate('en', '2026/11/15')).to.equal('');
    expect(formatIsoDate('fi', '')).to.equal('');
  });

  it('isBeforeToday is true only for dates before today', () => {
    expect(isBeforeToday('2000-01-01')).to.equal(true);
    expect(isBeforeToday(todayIso())).to.equal(false);
    expect(isBeforeToday(inYearsIso(1))).to.equal(false);
  });
});
