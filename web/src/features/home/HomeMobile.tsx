import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { mediaUrl } from '../../api/http';
import { useGetMyFridge } from '../../api/generated/endpoints/me/me';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { todayIso } from '../../lib/dates';
import { toCourse } from '../../ui/catalogue';
import { Card } from '../../ui/Card/Card';
import { ArrowRightIcon, BellIcon, BookIcon, CalendarIcon, CartIcon, ChefHatIcon, FridgeIcon, ListIcon } from '../../ui/Icon/icons';
import { TicketPhoto } from '../../ui/RecipeTicket/TicketPhoto';
import { Skeleton } from '../../ui/Skeleton/Skeleton';
import { useCapabilities } from '../auth/session';
import { useDashboard } from '../dashboard/useDashboard';
import { useMealPlan } from '../kitchen/kitchenData';
import styles from './HomeMobile.module.css';

/** Tonight's dinner from the planner, or an invitation to plan one. */
function Tonight() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canUsePlanner } = useCapabilities();
  const today = todayIso();
  const plan = useMealPlan(today, today, canUsePlanner);
  if (!canUsePlanner) return null;
  const entry = plan.data?.entries.find((candidate) => candidate.slot === 'dinner');
  const menuMain = entry?.target.menu?.items.find((item) => item.course === 'main')?.recipe ?? null;
  const recipe = entry?.target.recipe ?? menuMain;
  return (
    <section className={styles.block} aria-labelledby="home-tonight-title" data-cy="home-tonight">
      <h2 id="home-tonight-title" className={styles.h2}>
        {t('kitchenHome.tonight.title')}
      </h2>
      {plan.data === undefined ? (
        <Skeleton shape="block" />
      ) : entry && recipe ? (
        <Card className={styles.tonight}>
          <div className={styles.tonightPhoto}>
            <TicketPhoto imageUrl={mediaUrl(recipe.imageUrl)} alt="" course={toCourse(recipe.course)} seed={recipe.slug} data-cy="home-tonight-photo" />
          </div>
          <Link to={paths.recipe(lang, recipe.slug)} className={styles.tonightLink} data-cy="home-tonight-recipe">
            {recipe.title}
          </Link>
        </Card>
      ) : (
        <Card className={styles.empty}>
          <p className={styles.emptyText}>{t('kitchenHome.tonight.empty')}</p>
          <Link to={paths.kitchen(lang, 'planner')} className={styles.cta} data-cy="home-tonight-plan">
            {t('kitchenHome.tonight.plan')}
            <ArrowRightIcon size={16} />
          </Link>
        </Card>
      )}
    </section>
  );
}

/** The phone version of Kitchen Home: greeting, a bell card, two stat tiles, tonight's dinner and the My Kitchen links. */
export function HomeMobile() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canUseCookbooks, canSubmitRecipes, canUseShoppingList } = useCapabilities();
  const fridge = useGetMyFridge({ query: { staleTime: 60_000 } });
  const dashboard = useDashboard(true);

  const links = [
    { key: 'saved', to: paths.kitchen(lang, 'recipes'), icon: <ListIcon size={20} />, show: true },
    { key: 'menus', to: paths.kitchen(lang, 'menus'), icon: <ChefHatIcon size={20} />, show: true },
    { key: 'cookbooks', to: paths.kitchen(lang, 'cookbooks'), icon: <BookIcon size={20} />, show: canUseCookbooks },
    { key: 'planner', to: paths.kitchen(lang, 'planner'), icon: <CalendarIcon size={20} />, show: true },
    { key: 'shopping', to: paths.shoppingList(lang), icon: <CartIcon size={20} />, show: canUseShoppingList },
    { key: 'mine', to: paths.myRecipes(lang), icon: <ChefHatIcon size={20} />, show: canSubmitRecipes },
  ] as const;

  return (
    <div className={styles.mobile} data-cy="home-mobile">
      <Link to={paths.recipes(lang)} className={styles.bell} data-cy="home-bell-card">
        <span className={styles.bellIcon} aria-hidden="true">
          <BellIcon size={28} />
        </span>
        <span className={styles.bellText}>
          <strong className={styles.bellTitle}>{t('kitchenHome.bell.title')}</strong>
          <span>{t('kitchenHome.bell.body')}</span>
        </span>
        <ArrowRightIcon size={18} />
      </Link>

      <ul className={styles.tiles} data-cy="home-stats">
        <li>
          <Link to={paths.fridge(lang)} className={styles.tile} data-cy="home-stat-fridge">
            <FridgeIcon size={18} />
            <strong className={styles.tileValue}>{fridge.data ? fridge.data.items.length : '·'}</strong>
            <span className={styles.tileLabel}>{t('kitchenHome.stat.fridge')}</span>
          </Link>
        </li>
        <li>
          <Link to={paths.dashboard(lang)} className={styles.tile} data-cy="home-stat-saved">
            <ListIcon size={18} />
            <strong className={styles.tileValue}>{dashboard.data ? dashboard.data.savedRecipeCount : '·'}</strong>
            <span className={styles.tileLabel}>{t('kitchenHome.stat.saved')}</span>
          </Link>
        </li>
      </ul>

      <Tonight />

      <section className={styles.block} aria-labelledby="home-links-title" data-cy="home-kitchen-links">
        <h2 id="home-links-title" className={styles.h2}>
          {t('kitchenHome.kitchenTitle')}
        </h2>
        <ul className={styles.links}>
          {links
            .filter((link) => link.show)
            .map((link) => (
              <li key={link.key}>
                <Link to={link.to} className={styles.linkRow} data-cy={`home-kitchen-link-${link.key}`}>
                  {link.icon}
                  <span className={styles.linkText}>{t(`kitchenHome.links.${link.key}`)}</span>
                  <ArrowRightIcon size={16} />
                </Link>
              </li>
            ))}
        </ul>
      </section>
    </div>
  );
}
