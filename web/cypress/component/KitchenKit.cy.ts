// The Kitchen kit: Card, SummaryCard, CategoryTile, Button, Input, Select, Tabs, Avatar plan badge, ChoiceChips and ActionMenu.
// Behaviour and the sizes the design system promises (pill buttons at 40/48/54 px, 48 px fields with 16 px text). Owner: qa-test.
import { createElement, useState } from 'react';
import { ActionMenu } from '../../src/ui/ActionMenu/ActionMenu';
import { Avatar } from '../../src/ui/Avatar/Avatar';
import { Button } from '../../src/ui/Button/Button';
import type { ButtonSize, ButtonVariant } from '../../src/ui/Button/buttonClasses';
import { Card, type CardTone } from '../../src/ui/Card/Card';
import { CategoryTile, type CategoryTileSize } from '../../src/ui/CategoryTile/CategoryTile';
import type { ProductCategory } from '../../src/ui/catalogue';
import { ChoiceChips } from '../../src/ui/ChoiceChips/ChoiceChips';
import { Input } from '../../src/ui/Input/Input';
import { Select } from '../../src/ui/Select/Select';
import { SummaryCard } from '../../src/ui/SummaryCard/SummaryCard';
import { Tabs } from '../../src/ui/Tabs/Tabs';
import { dc } from '../support/dc';
import { mountApp } from '../support/mountApp';

function px(value: string): number {
  return Number.parseFloat(value);
}

/** WCAG contrast ratio of two opaque computed colours (`rgb(r, g, b)`). */
function contrast(first: string, second: string): number {
  const luminance = (color: string) => {
    const channels = (color.match(/[\d.]+/g) ?? []).map(Number);
    expect(channels[3] ?? 1, `${color} is opaque`).to.equal(1);
    const [r, g, b] = channels.slice(0, 3).map((channel) => {
      const c = channel / 255;
      return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r! + 0.7152 * g! + 0.0722 * b!;
  };
  const [light, dark] = [luminance(first), luminance(second)].sort((a, b) => b - a);
  return (light! + 0.05) / (dark! + 0.05);
}

describe('Card', () => {
  const tones: CardTone[] = ['plain', 'blush', 'lavender', 'mint', 'peach', 'rose'];

  it('every tone renders, and the pastel tones have a ground different from plain', () => {
    mountApp(
      'en',
      createElement(
        'div',
        null,
        ...tones.map((tone) => createElement(Card, { key: tone, tone, 'data-cy': `card-${tone}` }, tone)),
      ),
    );

    const grounds = new Map<string, string>();
    tones.forEach((tone) => {
      dc(`card-${tone}`).should('contain.text', tone).then(($card) => {
        grounds.set(tone, getComputedStyle($card[0] as HTMLElement).backgroundColor);
      });
    });
    cy.then(() => {
      const plain = grounds.get('plain');
      tones.filter((tone) => tone !== 'plain').forEach((tone) => {
        expect(grounds.get(tone), `${tone} ground`).not.to.equal(plain);
      });
    });
  });

  it('`as` changes the element, and data-cy and aria attributes pass through', () => {
    mountApp(
      'en',
      createElement(
        'div',
        null,
        createElement(Card, { as: 'section', 'aria-label': 'Facts', 'data-cy': 'card-section' }, 'a'),
        createElement(Card, { as: 'article', 'data-cy': 'card-article' }, 'b'),
        createElement(Card, { 'data-cy': 'card-div' }, 'c'),
      ),
    );

    dc('card-section').should('match', 'section').and('have.attr', 'aria-label', 'Facts');
    dc('card-article').should('match', 'article');
    dc('card-div').should('match', 'div');
  });

  it('flush has no padding and compact has less padding than the default', () => {
    mountApp(
      'en',
      createElement(
        'div',
        null,
        createElement(Card, { 'data-cy': 'card-default' }, 'x'),
        createElement(Card, { compact: true, 'data-cy': 'card-compact' }, 'x'),
        createElement(Card, { flush: true, 'data-cy': 'card-flush' }, 'x'),
      ),
    );

    dc('card-flush').should('have.css', 'padding-top', '0px');
    dc('card-default').then(($default) => {
      const base = px(getComputedStyle($default[0] as HTMLElement).paddingTop);
      dc('card-compact').should(($compact) => {
        expect(px(getComputedStyle($compact[0] as HTMLElement).paddingTop)).to.be.lessThan(base);
      });
    });
  });
});

describe('SummaryCard', () => {
  it('shows the label and the value, and omits the hint and the icon when not given', () => {
    mountApp('en', createElement(SummaryCard, { label: 'Saved recipes', value: '12', 'data-cy': 'summary' }));

    dc('summary').should('contain.text', 'Saved recipes').and('contain.text', '12');
    dc('summary').find('svg').should('not.exist');
    dc('summary').find('p').should('have.length', 2);
  });

  it('shows the hint, the icon and extra children when given', () => {
    mountApp(
      'en',
      createElement(
        SummaryCard,
        {
          label: 'Fridge',
          value: 4,
          hint: 'products inside',
          icon: createElement('svg', { 'data-cy': 'summary-icon', width: 12, height: 12 }),
          'data-cy': 'summary',
        },
        createElement('a', { href: '#x', 'data-cy': 'summary-link' }, 'Open'),
      ),
    );

    dc('summary').should('contain.text', 'products inside');
    dc('summary-icon').should('exist');
    dc('summary-link').should('have.text', 'Open');
  });
});

describe('CategoryTile', () => {
  const categories: ProductCategory[] = ['dairyAndEggs', 'vegetables', 'meatAndFish', 'pantry', 'unclassified'];

  it('has five categories, each with its own tint and icon, and is hidden from assistive technology', () => {
    mountApp(
      'en',
      createElement(
        'div',
        null,
        ...categories.map((category) => createElement(CategoryTile, { key: category, category, size: 'lg', 'data-cy': `tile-${category}` })),
      ),
    );

    const tints: string[] = [];
    const icons: string[] = [];
    categories.forEach((category) => {
      dc(`tile-${category}`).should('have.attr', 'aria-hidden', 'true').and('have.descendants', 'svg');
      dc(`tile-${category}`).then(($tile) => {
        tints.push(getComputedStyle($tile[0] as HTMLElement).backgroundColor);
        icons.push($tile.find('svg').html());
      });
    });
    cy.then(() => {
      expect(new Set(tints).size, 'distinct tints').to.equal(5);
      expect(new Set(icons).size, 'distinct icons').to.equal(5);
    });
  });

  it('comes in four sizes that grow from sm to lg, and fill takes the width of its parent', () => {
    const sizes: CategoryTileSize[] = ['sm', 'md', 'lg'];
    mountApp(
      'en',
      createElement(
        'div',
        null,
        ...sizes.map((size) => createElement(CategoryTile, { key: size, category: 'pantry', size, 'data-cy': `tile-${size}` })),
        createElement('div', { style: { width: 200, height: 120 } }, createElement(CategoryTile, { category: 'pantry', size: 'fill', 'data-cy': 'tile-fill' })),
      ),
    );

    const widths: number[] = [];
    sizes.forEach((size) => {
      dc(`tile-${size}`).then(($tile) => {
        widths.push($tile[0]!.getBoundingClientRect().width);
      });
    });
    cy.then(() => {
      expect(widths[0]).to.be.lessThan(widths[1]!);
      expect(widths[1]).to.be.lessThan(widths[2]!);
    });
    dc('tile-fill').invoke('outerWidth').should('equal', 200);
  });
});

describe('Button', () => {
  const sizes: [ButtonSize, number][] = [
    ['sm', 40],
    ['md', 48],
    ['lg', 54],
    ['xl', 54],
  ];

  sizes.forEach(([size, height]) => {
    it(`size ${size} is a ${height}px pill`, () => {
      mountApp('en', createElement(Button, { size, 'data-cy': 'btn' }, 'Go'));

      dc('btn').should(($button) => {
        const rect = $button[0]!.getBoundingClientRect();
        expect(rect.height, 'height').to.be.at.least(height).and.to.be.lessThan(height + 6);
        const radius = px(getComputedStyle($button[0]!).borderTopLeftRadius);
        expect(radius, 'pill radius').to.be.at.least(rect.height / 2);
      });
    });
  });

  it('every variant renders its own look, and the tint variant differs from primary', () => {
    const variants: ButtonVariant[] = ['primary', 'dark', 'outline', 'secondary', 'gold', 'ghost', 'tint', 'link', 'danger'];
    mountApp(
      'en',
      createElement(
        'div',
        null,
        ...variants.map((variant) => createElement(Button, { key: variant, variant, 'data-cy': `btn-${variant}` }, variant)),
      ),
    );

    const grounds = new Map<string, string>();
    variants.forEach((variant) => {
      dc(`btn-${variant}`).should('be.visible').then(($button) => {
        grounds.set(variant, getComputedStyle($button[0] as HTMLElement).backgroundColor);
      });
    });
    cy.then(() => {
      expect(grounds.get('tint')).not.to.equal(grounds.get('primary'));
      expect(grounds.get('danger')).not.to.equal(grounds.get('primary'));
      expect(grounds.get('dark')).not.to.equal(grounds.get('primary'));
    });
  });

  it('defaults to type=button and the block variant fills the width', () => {
    mountApp('en', createElement('div', { style: { width: 300 } }, createElement(Button, { block: true, 'data-cy': 'btn' }, 'Wide')));

    dc('btn').should('have.attr', 'type', 'button').invoke('outerWidth').should('equal', 300);
  });

  it('disabled uses the native attribute and does not click', () => {
    const onClick = cy.stub().as('click');
    mountApp('en', createElement(Button, { disabled: true, onClick, 'data-cy': 'btn' }, 'Go'));

    dc('btn').should('be.disabled').click({ force: true });
    cy.get('@click').should('not.have.been.called');
  });

  it('loading shows a spinner, sets aria-busy and aria-disabled, keeps focus, and ignores clicks', () => {
    const onClick = cy.stub().as('click');
    mountApp('en', createElement(Button, { loading: true, onClick, iconStart: createElement('i', { 'data-cy': 'btn-icon' }), 'data-cy': 'btn' }, 'Save'));

    dc('btn').should('have.attr', 'aria-busy', 'true').and('have.attr', 'aria-disabled', 'true').and('not.be.disabled');
    dc('btn-icon').should('not.exist');
    dc('btn').find('[aria-hidden="true"]').should('have.length', 1);
    dc('btn').focus().should('have.focus').click();
    cy.get('@click').should('not.have.been.called');
  });

  it('an explicit aria-busy is honoured without loading (not aria-disabled), and absent otherwise', () => {
    mountApp(
      'en',
      createElement(
        'div',
        null,
        createElement(Button, { 'aria-busy': true, disabled: true, 'data-cy': 'btn-busy' }, 'Busy'),
        createElement(Button, { 'data-cy': 'btn-idle' }, 'Idle'),
      ),
    );

    dc('btn-busy').should('have.attr', 'aria-busy', 'true').and('be.disabled').and('not.have.attr', 'aria-disabled');
    dc('btn-idle').should('not.have.attr', 'aria-busy');
  });

  it('an enabled button calls onClick', () => {
    const onClick = cy.stub().as('click');
    mountApp('en', createElement(Button, { onClick, 'data-cy': 'btn' }, 'Go'));

    dc('btn').click();
    cy.get('@click').should('have.been.calledOnce');
  });
});

describe('Input and Select', () => {
  it('the input is 48px tall with 16px text, and its label is wired to it', () => {
    mountApp('en', createElement(Input, { label: 'Email', 'data-cy': 'field' }));

    dc('field').should('have.css', 'font-size', '16px').invoke('outerHeight').should('equal', 48);
    cy.get('label').contains('Email').click();
    dc('field').should('have.focus');
  });

  it('the select is 48px tall with 16px text', () => {
    mountApp(
      'en',
      createElement(Select, {
        label: 'Course',
        options: [
          { value: 'a', label: 'Alpha' },
          { value: 'b', label: 'Beta' },
        ],
        'data-cy': 'select',
      }),
    );

    dc('select').should('have.css', 'font-size', '16px').invoke('outerHeight').should('equal', 48);
  });

  it('an error sets aria-invalid and aria-describedby, shows the error text, and keeps the hint', () => {
    mountApp('en', createElement(Input, { label: 'Email', hint: 'Work address', error: 'Enter a valid email', 'data-cy': 'field' }));

    dc('field').should('have.attr', 'aria-invalid', 'true');
    dc('field-error').should('have.text', 'Enter a valid email');
    dc('field').invoke('attr', 'aria-describedby').then((described) => {
      const ids = (described ?? '').split(' ');
      expect(ids).to.have.length(2);
      ids.forEach((id) => {
        cy.get(`[id="${id}"]`).should('exist');
      });
    });
  });

  it('a select error is announced the same way, and the required star is decorative', () => {
    mountApp('en', createElement(Select, { label: 'Course', required: true, error: 'Pick one', options: [{ value: 'a', label: 'Alpha' }], 'data-cy': 'select' }));

    dc('select').should('have.attr', 'aria-invalid', 'true').and('have.attr', 'required');
    dc('select-error').should('have.text', 'Pick one');
    cy.get('label [aria-hidden="true"]').should('have.text', ' *');
  });

  it('a field without an error has no aria-invalid', () => {
    mountApp('en', createElement(Input, { label: 'Name', 'data-cy': 'field' }));

    dc('field').should('not.have.attr', 'aria-invalid');
  });
});

function TabsHarness() {
  const [value, setValue] = useState<'a' | 'b' | 'c'>('a');
  return createElement(Tabs<'a' | 'b' | 'c'>, {
    label: 'Sections',
    value,
    onChange: setValue,
    'data-cy': 'tabs',
    items: [
      { id: 'a', label: 'Alpha', content: 'Panel A' },
      { id: 'b', label: 'Beta', content: 'Panel B' },
      { id: 'c', label: 'Gamma', content: 'Panel C' },
    ],
  });
}

describe('Tabs', () => {
  it('marks the selected tab, gives it the roving tabindex and shows its panel', () => {
    mountApp('en', createElement(TabsHarness));

    cy.get('[role="tablist"]').should('have.attr', 'aria-label', 'Sections');
    dc('tabs-tab-a').should('have.attr', 'aria-selected', 'true').and('have.attr', 'tabindex', '0');
    dc('tabs-tab-b').should('have.attr', 'aria-selected', 'false').and('have.attr', 'tabindex', '-1');
    dc('tabs-panel').should('contain.text', 'Panel A');
  });

  it('a click selects a tab', () => {
    mountApp('en', createElement(TabsHarness));

    dc('tabs-tab-b').click();

    dc('tabs-tab-b').should('have.attr', 'aria-selected', 'true');
    dc('tabs-panel').should('contain.text', 'Panel B');
  });

  it('the selected tab stands out from the strip with readable text, and the look follows the selection', () => {
    mountApp('en', createElement(TabsHarness));

    const assertLook = (selected: 'a' | 'b', other: 'a' | 'b') => {
      cy.get('[role="tablist"]').should(($list) => {
        const strip = getComputedStyle($list[0] as HTMLElement).backgroundColor;
        const tab = (id: string) => getComputedStyle($list[0]!.querySelector(`[data-cy="tabs-tab-${id}"]`)!);
        const fill = tab(selected).backgroundColor;
        expect(contrast(fill, strip), `selected fill ${fill} on strip ${strip}`).to.be.at.least(3);
        expect(contrast(tab(selected).color, fill), `selected text ${tab(selected).color} on ${fill}`).to.be.at.least(4.5);
        expect(tab(other).backgroundColor, 'unselected fill').not.to.equal(fill);
      });
    };

    assertLook('a', 'b');
    dc('tabs-tab-b').click();
    assertLook('b', 'a');
  });

  it('arrow keys, Home and End move the selection and the focus, wrapping at the ends', () => {
    mountApp('en', createElement(TabsHarness));

    dc('tabs-tab-a').focus();
    cy.press(Cypress.Keyboard.Keys.RIGHT);
    dc('tabs-tab-b').should('have.focus').and('have.attr', 'aria-selected', 'true');
    cy.press(Cypress.Keyboard.Keys.END);
    dc('tabs-tab-c').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.RIGHT);
    dc('tabs-tab-a').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.LEFT);
    dc('tabs-tab-c').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.HOME);
    dc('tabs-tab-a').should('have.focus').and('have.attr', 'aria-selected', 'true');
    dc('tabs-panel').should('contain.text', 'Panel A');
  });
});

describe('Avatar plan badge', () => {
  it('shows the badge text next to the avatar under <data-cy>-plan', () => {
    mountApp('en', createElement(Avatar, { kind: 'none', name: 'Ann', size: 'md', planBadge: 'PRO', 'data-cy': 'avatar' }));

    dc('avatar').should('contain.text', 'A');
    dc('avatar-plan').should('have.text', 'PRO');
  });

  it('shows no badge when planBadge is missing or empty', () => {
    mountApp(
      'en',
      createElement(
        'div',
        null,
        createElement(Avatar, { kind: 'none', name: 'Ann', size: 'md', 'data-cy': 'a1' }),
        createElement(Avatar, { kind: 'none', name: 'Bob', size: 'md', planBadge: '', 'data-cy': 'a2' }),
      ),
    );

    dc('a1-plan').should('not.exist');
    dc('a2-plan').should('not.exist');
  });
});

function ChipsHarness({ onChange }: { onChange: (value: string) => void }) {
  const [value, setValue] = useState('easy');
  return createElement(ChoiceChips<string>, {
    label: 'Difficulty',
    value,
    required: true,
    'data-cy': 'chips',
    onChange: (next: string) => {
      onChange(next);
      setValue(next);
    },
    options: [
      { value: 'easy', label: 'Easy', 'data-cy': 'chips-easy' },
      { value: 'medium', label: 'Medium', 'data-cy': 'chips-medium' },
      { value: 'hard', label: 'Hard', 'data-cy': 'chips-hard' },
    ],
  });
}

describe('ChoiceChips', () => {
  it('is a labelled radiogroup with the current value checked', () => {
    mountApp('en', createElement(ChipsHarness, { onChange: cy.stub().as('change') }));

    dc('chips').should('have.attr', 'role', 'radiogroup').and('have.attr', 'aria-required', 'true');
    dc('chips').should('have.attr', 'aria-labelledby').then((id) => {
      cy.get(`[id="${id}"]`).should('have.text', 'Difficulty');
    });
    dc('chips-easy').should('be.checked');
    dc('chips-hard').should('not.be.checked');
  });

  it('clicking a pill selects it and reports the value', () => {
    mountApp('en', createElement(ChipsHarness, { onChange: cy.stub().as('change') }));

    cy.contains('label', 'Hard').click();

    dc('chips-hard').should('be.checked');
    dc('chips-easy').should('not.be.checked');
    cy.get('@change').should('have.been.calledOnceWithExactly', 'hard');
  });

  it('arrow keys move through the options like native radios', () => {
    mountApp('en', createElement(ChipsHarness, { onChange: cy.stub().as('change') }));

    dc('chips-easy').focus();
    cy.press(Cypress.Keyboard.Keys.RIGHT);

    dc('chips-medium').should('have.focus').and('be.checked');
    cy.get('@change').should('have.been.calledWith', 'medium');
  });
});

describe('ActionMenu', () => {
  function mountMenu() {
    const onEdit = cy.stub().as('edit');
    const onDelete = cy.stub().as('delete');
    // The panel lines up with the button's right edge and opens leftwards: leave room on the left.
    mountApp(
      'en',
      createElement(
        'div',
        { style: { marginLeft: 320, paddingTop: 8 } },
        createElement(ActionMenu, {
          label: 'More actions for Soup',
          'data-cy': 'menu',
          items: [
            { key: 'edit', label: 'Edit', onSelect: onEdit, 'data-cy': 'menu-edit' },
            { key: 'off', label: 'Off', disabled: true, onSelect: cy.stub(), 'data-cy': 'menu-off' },
            { key: 'delete', label: 'Delete', tone: 'danger', onSelect: onDelete, 'data-cy': 'menu-delete' },
          ],
        }),
        createElement('button', { type: 'button', 'data-cy': 'outside' }, 'Outside'),
      ),
    );
  }

  it('the trigger is named, collapsed by default, and opens a menu of items', () => {
    mountMenu();

    dc('menu').should('have.attr', 'aria-label', 'More actions for Soup').and('have.attr', 'aria-expanded', 'false').and('have.attr', 'aria-haspopup', 'menu');
    dc('menu-panel').should('not.exist');

    dc('menu').click();

    dc('menu').should('have.attr', 'aria-expanded', 'true');
    dc('menu-panel').should('have.attr', 'role', 'menu');
    dc('menu-edit').should('have.attr', 'role', 'menuitem');
  });

  it('choosing an item runs it, closes the menu and returns focus to the button', () => {
    mountMenu();

    dc('menu').click();
    dc('menu-delete').click();

    cy.get('@delete').should('have.been.calledOnce');
    dc('menu-panel').should('not.exist');
    dc('menu').should('have.focus');
  });

  it('Escape closes the menu and returns focus to the button', () => {
    mountMenu();

    dc('menu').click();
    dc('menu-edit').focus();
    cy.press(Cypress.Keyboard.Keys.ESC);

    dc('menu-panel').should('not.exist');
    dc('menu').should('have.focus');
  });

  it('arrow keys move between the enabled items and skip the disabled one', () => {
    mountMenu();

    dc('menu').click();
    dc('menu-edit').focus();
    cy.press(Cypress.Keyboard.Keys.DOWN);
    dc('menu-delete').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.DOWN);
    dc('menu-edit').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.UP);
    dc('menu-delete').should('have.focus');
  });

  it('a click outside closes it, and a disabled item cannot run', () => {
    mountMenu();

    dc('menu').click();
    dc('menu-off').should('be.disabled');
    dc('outside').click();

    dc('menu-panel').should('not.exist');
  });
});
