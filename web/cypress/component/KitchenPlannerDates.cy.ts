/// <reference types="cypress" />
// The pure calendar helpers of My Kitchen's planner (no mount): Monday-first weeks, month and quarter ranges, the step
// between views, the address parsing and the cookbook text limits. Owner: qa-test.
import {
  addDays,
  addMonths,
  daysOf,
  monthEnd,
  monthStart,
  monthWeeks,
  quarterMonths,
  quarterStart,
  startOfWeek,
  stepAnchor,
  toAnchor,
  toPlannerView,
  visibleRange,
} from '../../src/features/kitchen/planner/plannerDates';
import { MAX_COOKBOOK_DESCRIPTION, MAX_COOKBOOK_ENTRIES, MAX_COOKBOOK_NAME } from '../../src/features/kitchen/cookbooks/cookbookLimits';
import { foldText } from '../../src/features/kitchen/kitchenText';

describe('Planner dates: weeks start on Monday', () => {
  it('a Sunday belongs to the week that began the Monday six days before', () => {
    // 2026-11-15 is a Sunday.
    expect(startOfWeek('2026-11-15')).to.equal('2026-11-09');
  });

  it('a Monday is its own week start', () => {
    expect(startOfWeek('2026-11-16')).to.equal('2026-11-16');
  });

  it('the week view covers seven days from that Monday', () => {
    const range = visibleRange('week', '2026-11-18');

    expect(range).to.deep.equal({ from: '2026-11-16', to: '2026-11-22' });
    expect(daysOf(range)).to.have.length(7);
  });
});

describe('Planner dates: months and quarters', () => {
  it('a month runs from its first to its last day, leap years included', () => {
    expect(monthStart('2028-02-17')).to.equal('2028-02-01');
    expect(monthEnd('2028-02-17')).to.equal('2028-02-29');
    expect(monthEnd('2027-02-03')).to.equal('2027-02-28');
  });

  it('a quarter starts on the first month of its calendar quarter', () => {
    expect(quarterStart('2026-11-15')).to.equal('2026-10-01');
    expect(quarterStart('2026-05-02')).to.equal('2026-04-01');
    expect(quarterMonths('2026-02-10')).to.deep.equal(['2026-01-01', '2026-02-01', '2026-03-01']);
  });

  it('the quarter view spans its three whole months', () => {
    expect(visibleRange('quarter', '2026-11-15')).to.deep.equal({ from: '2026-10-01', to: '2026-12-31' });
  });

  it('month weeks are Monday-first and pad the first and last week with blanks', () => {
    // 2026-11-01 is a Sunday: the first row is six blanks (Mon to Sat of the week before) and the 1st.
    const weeks = monthWeeks('2026-11-15');

    expect(weeks[0]).to.deep.equal([null, null, null, null, null, null, '2026-11-01']);
    expect((weeks.at(-1) ?? []).filter((day) => day !== null)).to.include('2026-11-30');
    weeks.forEach((week) => expect(week).to.have.length(7));
  });
});

describe('Planner dates: stepping and addresses', () => {
  it('adding months keeps the day of month when the target month is long enough', () => {
    expect(addMonths('2026-11-15', 1)).to.equal('2026-12-15');
  });

  it('adding months clamps to the end of a shorter month', () => {
    expect(addMonths('2026-01-31', 1)).to.equal('2026-02-28');
    expect(addMonths('2028-01-31', 1)).to.equal('2028-02-29');
  });

  it('adding days crosses month and year boundaries', () => {
    expect(addDays('2026-12-31', 1)).to.equal('2027-01-01');
    expect(addDays('2026-03-01', -1)).to.equal('2026-02-28');
  });

  it('a step moves the anchor by the view: a week, a month, a quarter, a day', () => {
    expect(stepAnchor('day', '2026-11-15', 1)).to.equal('2026-11-16');
    expect(stepAnchor('week', '2026-11-15', -1)).to.equal('2026-11-08');
    expect(stepAnchor('month', '2026-11-15', 1)).to.equal('2026-12-15');
    expect(stepAnchor('quarter', '2026-11-15', 1)).to.equal('2027-02-15');
  });

  it('an unknown view falls back to the week, an unknown date to today', () => {
    expect(toPlannerView('yearly')).to.equal('week');
    expect(toPlannerView('month')).to.equal('month');
    expect(toAnchor('2026-13-45')).to.match(/^\d{4}-\d{2}-\d{2}$/);
    expect(toAnchor('2026-06-01')).to.equal('2026-06-01');
  });
});

describe('My Kitchen text rules', () => {
  it('folds accents and case for search: Cyrillic lowercases, Latin accents drop', () => {
    expect(foldText('Crème Brûlée')).to.equal('creme brulee');
    expect(foldText('Доматена СУПА')).to.equal('доматена супа');
  });

  it('the cookbook limits are the API limits: 80 name, 300 description, 200 entries', () => {
    expect(MAX_COOKBOOK_NAME).to.equal(80);
    expect(MAX_COOKBOOK_DESCRIPTION).to.equal(300);
    expect(MAX_COOKBOOK_ENTRIES).to.equal(200);
  });
});
