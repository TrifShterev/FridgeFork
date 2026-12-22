import { useTranslation } from 'react-i18next';
import { mediaUrl } from '../../api/http';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { toCourse } from '../../ui/catalogue';
import { CloseIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import { RecipeCard } from '../../ui/RecipeCard/RecipeCard';
import { RecipeCardSkeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { cardNutrition } from '../results/cardNutrition';
import { cardRating } from '../results/cardRating';
import { CookbookCard } from './cookbooks/CookbookCard';
import { MIN_SEARCH_LENGTH, useKitchenSearch } from './kitchenData';
import styles from './Kitchen.module.css';
import { KitchenAddToList } from './KitchenAddToList';
import { KitchenMenuCard } from './menus/KitchenMenuCard';
import { MenuActions } from './menus/MenuActions';

export interface KitchenSearchBoxProps {
  value: string;
  onChange: (value: string) => void;
}

/** The search field above the tabs, with a clear button. */
export function KitchenSearchBox({ value, onChange }: KitchenSearchBoxProps) {
  const { t } = useTranslation();
  return (
    <form
      className={styles.search}
      role="search"
      onSubmit={(event) => {
        event.preventDefault();
      }}
    >
      <Input
        type="search"
        className={styles.searchField}
        label={t('kitchen.search.label')}
        placeholder={t('kitchen.search.placeholder')}
        value={value}
        maxLength={80}
        autoComplete="off"
        onChange={(event) => {
          onChange(event.target.value);
        }}
        data-cy="kitchen-search"
      />
      {value === '' ? null : (
        <Button
          variant="outline"
          size="lg"
          iconStart={<CloseIcon />}
          onClick={() => {
            onChange('');
          }}
          data-cy="kitchen-search-clear"
        >
          {t('kitchen.search.clear')}
        </Button>
      )}
    </form>
  );
}

/** Grouped hits for the search text: recipes, menus and cookbooks, each with a count. */
export function KitchenSearchResults({ query }: { query: string }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const search = useKitchenSearch(query);

  if (query.length < MIN_SEARCH_LENGTH) {
    return (
      <p className={styles.lead} data-cy="kitchen-search-hint">
        {t('kitchen.search.tooShort', { min: MIN_SEARCH_LENGTH })}
      </p>
    );
  }
  if (search.isError) {
    return (
      <div className={styles.section} role="alert" data-cy="kitchen-search-error">
        <p className={styles.error}>{t('kitchen.search.failed')}</p>
        <Button
          variant="outline"
          size="md"
          onClick={() => {
            void search.refetch();
          }}
          data-cy="kitchen-search-retry"
        >
          {t('errors.retry')}
        </Button>
      </div>
    );
  }
  if (!search.data) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.grid} data-cy="kitchen-search-loading">
        <RecipeCardSkeleton />
        <RecipeCardSkeleton />
        <RecipeCardSkeleton />
      </SkeletonGroup>
    );
  }

  const { recipes, menus, cookbooks } = search.data;
  if (recipes.length + menus.length + cookbooks.length === 0) {
    return (
      <section className={styles.section} aria-live="polite" data-cy="kitchen-search-empty">
        <h2 className={styles.h3}>{t('kitchen.search.emptyTitle', { query })}</h2>
        <p className={styles.lead}>{t('kitchen.search.emptyBody')}</p>
      </section>
    );
  }

  return (
    <div className={styles.stack} aria-live="polite" data-cy="kitchen-search-results">
      {recipes.length > 0 ? (
        <section className={styles.group} aria-labelledby="kitchen-search-recipes-title" data-cy="kitchen-search-recipes">
          <h2 id="kitchen-search-recipes-title" className={styles.h3} data-cy="kitchen-search-recipes-title">
            {t('kitchen.search.recipes', { count: recipes.length })}
          </h2>
          <ul className={styles.grid}>
            {recipes.map((recipe) => (
              <li key={recipe.recipeId} className={styles.item}>
                <RecipeCard
                  variant="compact"
                  title={recipe.title}
                  href={paths.recipe(lang, recipe.slug)}
                  course={toCourse(recipe.course)}
                  seed={recipe.slug}
                  imageUrl={mediaUrl(recipe.imageUrl)}
                  totalMinutes={recipe.minutes}
                  {...cardRating(recipe)}
                  {...cardNutrition(recipe)}
                  footerAction={<KitchenAddToList recipeIds={[recipe.recipeId]} title={recipe.title} data-cy="kitchen-search-add-to-list" />}
                  data-cy="kitchen-search-recipe"
                />
              </li>
            ))}
          </ul>
        </section>
      ) : null}
      {menus.length > 0 ? (
        <section className={styles.group} aria-labelledby="kitchen-search-menus-title" data-cy="kitchen-search-menus">
          <h2 id="kitchen-search-menus-title" className={styles.h3} data-cy="kitchen-search-menus-title">
            {t('kitchen.search.menus', { count: menus.length })}
          </h2>
          <ul className={styles.grid}>
            {menus.map((menu) => (
              <li key={`${menu.kind}:${menu.id}`} className={styles.item}>
                <KitchenMenuCard menu={menu} actions={<MenuActions menu={menu} />} />
              </li>
            ))}
          </ul>
        </section>
      ) : null}
      {cookbooks.length > 0 ? (
        <section className={styles.group} aria-labelledby="kitchen-search-cookbooks-title" data-cy="kitchen-search-cookbooks">
          <h2 id="kitchen-search-cookbooks-title" className={styles.h3} data-cy="kitchen-search-cookbooks-title">
            {t('kitchen.search.cookbooks', { count: cookbooks.length })}
          </h2>
          <ul className={styles.grid}>
            {cookbooks.map((book) => (
              <li key={book.id} className={styles.item}>
                <CookbookCard book={book} data-cy="kitchen-search-cookbook" />
              </li>
            ))}
          </ul>
        </section>
      ) : null}
    </div>
  );
}
