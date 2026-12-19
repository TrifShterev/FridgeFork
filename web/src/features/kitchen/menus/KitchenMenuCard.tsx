import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { mediaUrl } from '../../../api/http';
import type { KitchenMenuDto } from '../../../api/generated/model/kitchenMenuDto';
import { KitchenMenuKind } from '../../../api/generated/model/kitchenMenuKind';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { cardNutrition } from '../../results/cardNutrition';
import { MenuTicket } from '../../../ui/MenuTicket/MenuTicket';
import { KitchenAddToList } from '../KitchenAddToList';
import { useMenuTitle } from '../kitchenText';

export interface KitchenMenuCardProps {
  menu: KitchenMenuDto;
  /** 1-based position, printed as "MENU 1". */
  index?: number;
  /** Buttons for the card foot (rename, edit, remove ...). */
  actions?: ReactNode;
  /** The card sits directly in a list of tickets (it then renders the `<li>` itself). */
  inList?: boolean;
  /** Hides "Add to shopping list" (a card that shows someone else's menu). */
  hideAddToList?: boolean;
}

/**
 * A saved (generated) or custom menu as a MenuTicket: its dishes in order, the products still missing (from the
 * API), and the card's actions. A dish that is no longer listed is plain text marked as unavailable. "Add missing"
 * shows only when something is missing. Generated menus keep the `dashboard-menu` selector, custom ones `kitchen-menu`.
 */
export function KitchenMenuCard({ menu, index = 1, inList = false, actions, hideAddToList = false }: KitchenMenuCardProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const menuTitle = useMenuTitle();
  const generated = menu.kind === KitchenMenuKind.generated;
  const cy = generated ? 'dashboard-menu' : 'kitchen-menu';
  const title = menuTitle(menu);
  const courseIds = menu.items.flatMap((item) => (item.recipe === null ? [] : [item.recipeId]));
  const main = menu.items.find((item) => item.course === 'main' && item.recipe !== null)?.recipe ?? menu.items.find((item) => item.recipe !== null)?.recipe ?? null;

  return (
    <MenuTicket
      index={index}
      title={title}
      courses={menu.items.map(({ course, recipeId, recipe }) => ({
        course,
        title: recipe === null ? t('dashboard.menuDishGone') : recipe.title,
        href: recipe === null ? '' : paths.recipe(lang, recipe.slug),
        minutes: recipe === null ? 0 : recipe.minutes,
        imageUrl: recipe === null ? null : mediaUrl(recipe.imageUrl),
        seed: recipe === null ? recipeId : recipe.slug,
        gone: recipe === null,
        ...(recipe === null ? {} : cardNutrition(recipe)),
      }))}
      totalMinutes={menu.totalMinutes}
      missing={menu.missing.map((product) => product.name)}
      {...(main ? { cookHref: paths.recipe(lang, main.slug) } : {})}
      planAction={actions}
      footerAction={
        hideAddToList ? undefined : <KitchenAddToList recipeIds={courseIds} title={title} data-cy="kitchen-menu-add-to-list" />
      }
      standalone={!inList}
      data-cy={cy}
    />
  );
}
