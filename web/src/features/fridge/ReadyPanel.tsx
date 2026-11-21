import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { Card } from '../../ui/Card/Card';
import { CheckIcon } from '../../ui/Icon/icons';
import styles from './ReadyPanel.module.css';
import { MENUS_AT, RECIPES_AT } from './gates';
import { useFridge } from './useFridge';

interface GateRowProps {
  kind: 'recipes' | 'menus';
  at: number;
  count: number;
}

/** One line of the panel: a check or an empty ring, the label, and the word "Ready" or "2 more" (never colour alone). */
function GateRow({ kind, at, count }: GateRowProps) {
  const { t } = useTranslation();
  const ready = count >= at;
  return (
    <li className={styles.row} data-cy={`fridge-gate-${kind}`}>
      <span className={ready ? styles.tick : styles.ring} aria-hidden="true">
        {ready ? <CheckIcon size={14} /> : null}
      </span>
      <span className={styles.label}>{t(`fridge.ready.${kind}`, { count: at })}</span>
      <span className={ready ? styles.statusReady : styles.status} data-cy={`fridge-gate-${kind}-hint`}>
        {ready ? t('fridge.ready.ready') : t('fridge.ready.more', { count: at - count })}
      </span>
    </li>
  );
}

/**
 * "Ready to cook": whether the fridge has enough products for recipes (3+) and menus (6+), and the button to find them.
 * Below the minimum the button says why it is off, instead of leading to a dead-end page.
 */
export function ReadyPanel() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { items } = useFridge();
  const findReasonId = useId();
  const count = items.length;
  const missing = Math.max(RECIPES_AT - count, 0);

  return (
    <Card tone="blush" as="section" className={styles.panel} aria-labelledby="fridge-ready-title" data-cy="fridge-ready">
      <h2 id="fridge-ready-title" className={styles.title}>
        {t('fridge.ready.title')}
      </h2>
      <ul className={styles.rows}>
        <GateRow kind="recipes" at={RECIPES_AT} count={count} />
        <GateRow kind="menus" at={MENUS_AT} count={count} />
      </ul>
      <div className={styles.find} data-cy="fridge-find-wrap">
        {missing === 0 ? (
          <ButtonLink to={paths.recipes(lang)} variant="primary" size="lg" block data-cy="fridge-find">
            {t('fridge.find')}
          </ButtonLink>
        ) : (
          <>
            <Button variant="primary" size="lg" block aria-disabled="true" aria-describedby={findReasonId} data-cy="fridge-find">
              {t('fridge.find')}
            </Button>
            <p id={findReasonId} className={styles.reason} data-cy="fridge-find-reason">
              {count === 0 ? t('fridge.findNeedsProducts', { min: RECIPES_AT }) : t('fridge.findNeedsMore', { count: missing })}
            </p>
          </>
        )}
      </div>
    </Card>
  );
}
