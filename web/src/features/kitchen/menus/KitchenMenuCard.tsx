import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { KitchenMenuDto } from '../../../api/generated/model/kitchenMenuDto';
import { KitchenMenuKind } from '../../../api/generated/model/kitchenMenuKind';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { formatDate, formatDuration } from '../../../ui/format';
import dashboardStyles from '../../dashboard/Dashboard.module.css';
import menuStyles from '../../results/MenuCard.module.css';
import { KitchenAddToList } from '../KitchenAddToList';
import { useMenuTitle } from '../kitchenText';

export interface KitchenMenuCardProps {
  menu: KitchenMenuDto;
  /** Buttons for the card foot (rename, edit, remove ...). */
  actions?: ReactNode;
  /** Hides "Add to shopping list" (a card that shows someone else's menu). */
  hideAddToList?: boolean;
}

/**
 * A saved (generated) or custom menu: its dishes in order, each with its course. A dish that is no longer listed
 * is shown as unavailable. Generated menus keep the `dashboard-menu-*` selectors, custom ones use `kitchen-menu-*`.
 */
export function KitchenMenuCard({ menu, actions, hideAddToList = false }: KitchenMenuCardProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const titleId = useId();
  const menuTitle = useMenuTitle();
  const generated = menu.kind === KitchenMenuKind.generated;
  const cy = generated ? 'dashboard-menu' : 'kitchen-menu';
  const title = menuTitle(menu);
  const courseIds = menu.items.flatMap((item) => (item.recipe === null ? [] : [item.recipeId]));

  return (
    <article className={menuStyles.card} aria-labelledby={titleId} data-cy={cy} data-menu-id={menu.id}>
      <header className={menuStyles.head}>
        <div>
          <p className={menuStyles.eyebrow}>
            {generated ? t('dashboard.savedOn', { date: formatDate(lang, menu.createdAt) }) : t('kitchen.menus.yourMenu')}
          </p>
          <h3 id={titleId} className={menuStyles.title} data-cy={`${cy}-title`}>
            {title}
          </h3>
        </div>
      </header>

      <ul className={menuStyles.courses}>
        {menu.items.map(({ course, recipeId, recipe }) => (
          <li key={recipeId} className={menuStyles.course} data-cy={generated ? `${cy}-${course}` : `${cy}-item`}>
            <span className={menuStyles.courseLabel}>{t(`course.${course}`)}</span>
            <span className={menuStyles.dish}>
              {recipe === null ? (
                <span className={dashboardStyles.unavailableDish} data-cy={`${cy}-unavailable`}>
                  {t('dashboard.menuDishGone')}
                </span>
              ) : (
                <Link to={paths.recipe(lang, recipe.slug)} className={menuStyles.dishLink} data-cy={`${cy}-recipe`}>
                  {recipe.title}
                </Link>
              )}
            </span>
            <span className={menuStyles.minutes}>{recipe === null ? '' : formatDuration(t, recipe.minutes)}</span>
          </li>
        ))}
      </ul>

      <footer className={menuStyles.footer}>
        <p className={menuStyles.total} data-cy={`${cy}-total`}>
          {t('results.total', { time: formatDuration(t, menu.totalMinutes) })}
        </p>
        {menu.isComplete ? null : (
          <p className={menuStyles.missing} data-cy={`${cy}-incomplete`}>
            {t('dashboard.menuIncomplete')}
          </p>
        )}
        {hideAddToList ? null : <KitchenAddToList recipeIds={courseIds} title={title} data-cy="kitchen-menu-add-to-list" />}
        {actions}
      </footer>
    </article>
  );
}
