import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { Trans, useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import type { ProductDto } from '../../api/generated/model/productDto';
import { paths } from '../../app/paths';
import { BLOG_ARTICLE } from '../../blog/articles';
import { blogArticlePath } from '../../blog/links';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Autocomplete, type AutocompleteOption } from '../../ui/Autocomplete/Autocomplete';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { ArrowRightIcon } from '../../ui/Icon/icons';
import { useToast } from '../../ui/Toast/toastContext';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { RECIPES_AT } from '../fridge/gates';
import { fetchProducts, useProductSearch } from '../fridge/productQueries';
import { QuickAdd } from '../fridge/QuickAdd';
import { useFridge } from '../fridge/useFridge';
import { HandBell } from '../spin/HandBell';
import styles from './LandingHero.module.css';

/** The FridgeFork cook, a see-through WebP (React hoists the image preload of the high-priority <img> into the prerendered head): 420px for standard screens, 768px for high-density displays. It is the LCP element, so it is never lazy. */
const HERO_IMAGE_SRC = '/images/landing/cook-hero-768.webp';
const HERO_IMAGE_SRCSET = '/images/landing/cook-hero-420.webp 420w, /images/landing/cook-hero-768.webp 768w';
const HERO_IMAGE_SIZES = '(max-width: 361px) calc(100vw - 32px), 330px';

const SEARCH_LIMIT = 8;
const SEARCH_DELAY_MS = 200;

function toOption(product: ProductDto): AutocompleteOption {
  return {
    id: product.id,
    label: product.name,
    category: product.category,
    ...(product.matchedSynonym ? { hint: product.matchedSynonym } : {}),
  };
}

/**
 * The landing hero: the value proposition, an inline product field with quick chips (each product goes straight into
 * the guest fridge) and the bell. Ringing it opens Suggestions once there are enough products, otherwise the fridge.
 */
export function LandingHero() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const rouletteHref = blogArticlePath(lang, BLOG_ARTICLE.dinnerRoulette) ?? paths.blogPost(lang, BLOG_ARTICLE.dinnerRoulette);
  const navigate = useNavigate();
  const toast = useToast();
  const queryClient = useQueryClient();
  const { items, add, maxItems } = useFridge();
  const [text, setText] = useState('');
  const [error, setError] = useState<string | undefined>();
  const [announcement, setAnnouncement] = useState({ text: '', n: 0 });

  const search = text.trim();
  const debounced = useDebouncedValue(search, SEARCH_DELAY_MS);
  const results = useProductSearch({ search: debounced, limit: SEARCH_LIMIT }, lang, debounced !== '');
  const products = debounced === '' ? [] : (results.data?.items ?? []);
  const loading = search !== '' && (search !== debounced || results.isFetching);

  const announce = (message: string) => {
    setAnnouncement((current) => ({ text: message, n: current.n + 1 }));
  };

  const addProduct = async (product: ProductDto) => {
    try {
      if ((await add(product)) === 'full') {
        toast.show({ message: t('fridge.full', { max: maxItems }), tone: 'error', 'data-cy': 'landing-full' });
        return;
      }
    } catch {
      toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'landing-add-error' });
      return;
    }
    setText('');
    setError(undefined);
    announce(t('fridge.added', { name: product.name }));
  };

  const submitText = async (raw: string) => {
    const typed = raw.trim();
    if (typed === '') return;
    let candidates: readonly ProductDto[] = products;
    if (typed !== debounced || candidates.length === 0) {
      try {
        candidates = (await fetchProducts(queryClient, { search: typed, limit: SEARCH_LIMIT }, lang)).items;
      } catch {
        toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'landing-search-error' });
        return;
      }
    }
    const lower = typed.toLocaleLowerCase(lang);
    // Only an exact name is added; a near match is picked from the list by the user.
    const match = candidates.find((product) => product.name.toLocaleLowerCase(lang) === lower);
    if (match) {
      await addProduct(match);
      return;
    }
    const message = candidates.length === 0 ? t('fridge.notFound', { name: typed }) : t('fridge.pickSuggestion', { count: candidates.length });
    setError(message);
    announce(message);
  };

  const ring = () => {
    void navigate(items.length >= RECIPES_AT ? paths.recipes(lang) : paths.fridge(lang));
  };

  return (
    <section className={styles.hero} aria-labelledby="landing-title" data-cy="landing-hero">
      <div className={styles.inner}>
        <div className={styles.copy}>
          <p className={styles.eyebrow}>{t('landing.eyebrow')}</p>
          <h1 id="landing-title" className={styles.title} data-cy="landing-title">
            <Trans i18nKey="landing.title" components={{ em: <em /> }} />
          </h1>
          <p className={styles.lead}>{t('landing.subtitle')}</p>

          <form
            className={styles.form}
            onSubmit={(event) => {
              event.preventDefault();
              void submitText(text);
            }}
            noValidate
            data-cy="landing-form"
          >
            <Autocomplete
              className={styles.field}
              label={t('fridge.productLabel')}
              placeholder={t('fridge.productPlaceholder')}
              value={text}
              onValueChange={(value) => {
                setText(value);
                setError(undefined);
              }}
              {...(error ? { error } : {})}
              errorDataCy="landing-product-error"
              options={products.map(toOption)}
              loading={loading}
              onSelect={(option) => {
                const product = products.find((entry) => entry.id === option.id);
                if (product) void addProduct(product);
              }}
              onSubmitText={(typed) => {
                void submitText(typed);
              }}
              data-cy="landing-product"
            />
          </form>

          <div className={styles.quick}>
            <p className={styles.quickLabel} id="landing-quick-label">
              {t('landing.quickLabel')}
            </p>
            <ul className={styles.chips} aria-labelledby="landing-quick-label" data-cy="landing-quick-add">
              <QuickAdd
                lang={lang}
                fridgeIds={new Set(items.map((item) => item.productId))}
                onPick={(product) => {
                  void addProduct(product);
                }}
              />
            </ul>
          </div>

          <div className={styles.actions}>
            <ButtonLink to={paths.fridge(lang)} variant="primary" size="xl" iconEnd={<ArrowRightIcon />} data-cy="landing-cta">
              {t('landing.cta')}
            </ButtonLink>
            {items.length > 0 ? (
              <p className={styles.count} data-cy="landing-fridge-count">
                {t('landing.fieldAdded', { count: items.length })}
              </p>
            ) : null}
          </div>
          <VisuallyHidden role="status" aria-live="polite" data-cy="landing-announcement">
            <span key={announcement.n}>{announcement.text}</span>
          </VisuallyHidden>
        </div>

        <div className={styles.stage}>
          <div className={styles.stageMain}>
            <HandBell onRing={ring} size="sm" note={t('landing.bellNote')} label={t('landing.bellLabel')} data-cy="landing-bell" />
            <Link
              className={styles.heroImageLink}
              to={paths.fridge(lang)}
              aria-label={t('landing.imageLinkLabel')}
              data-cy="landing-fridge-image-link"
            >
              <img
                className={styles.heroImage}
                src={HERO_IMAGE_SRC}
                srcSet={HERO_IMAGE_SRCSET}
                sizes={HERO_IMAGE_SIZES}
                width={768}
                height={748}
                alt={t('landing.imageAlt')}
                decoding="async"
                fetchPriority="high"
              />
            </Link>
            <div className={styles.snapAction}>
              <p className={styles.promoNote}>{t('landing.snapInvite')}</p>
              <ButtonLink
                to={paths.snapMyFridge(lang)}
                variant="primary"
                size="lg"
                iconEnd={<ArrowRightIcon />}
                data-cy="landing-hero-snap"
              >
                {t('landing.snapHeroCta')}
              </ButtonLink>
            </div>
          </div>
          <a className={styles.rouletteCard} href={rouletteHref} data-cy="landing-roulette-link">
            <span className={styles.rouletteEyebrow}>{t('landing.rouletteEyebrow')}</span>
            <h2 className={styles.rouletteTitle}>{t('landing.rouletteTitle')}</h2>
            <p className={styles.rouletteBody}>{t('landing.rouletteBody')}</p>
            <span className={styles.rouletteCta}>
              {t('landing.rouletteCta')}
              <ArrowRightIcon size={16} />
            </span>
          </a>
        </div>
      </div>
    </section>
  );
}
