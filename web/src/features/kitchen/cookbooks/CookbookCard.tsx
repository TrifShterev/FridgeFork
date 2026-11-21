import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { mediaUrl } from '../../../api/http';
import type { CookbookSummaryDto } from '../../../api/generated/model/cookbookSummaryDto';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { cx } from '../../../ui/cx';
import { BookIcon } from '../../../ui/Icon/icons';
import styles from './CookbookCard.module.css';

/** Photos in the collage. */
const COLLAGE = 3;

function Collage({ urls, dataCy }: { urls: readonly string[]; dataCy: string }) {
  // No photos at all: one rose tile with the book icon. Otherwise three tiles; a missing photo is a rose placeholder tile.
  if (urls.length === 0) {
    return (
      <div className={cx(styles.collage, styles.empty)} data-cy={`${dataCy}-cover`}>
        <span className={cx(styles.tile, styles.placeholder)} data-cy={`${dataCy}-cover-placeholder`}>
          <BookIcon size={40} />
        </span>
      </div>
    );
  }
  return (
    <div className={styles.collage} data-cy={`${dataCy}-cover`}>
      {Array.from({ length: COLLAGE }, (_, index) => {
        const url = urls[index];
        return url === undefined ? (
          <span key={index} className={cx(styles.tile, styles.placeholder)} data-cy={`${dataCy}-cover-placeholder`}>
            <BookIcon size={22} />
          </span>
        ) : (
          <span key={url} className={styles.tile}>
            <img className={styles.image} src={url} alt="" width={320} height={320} loading="lazy" decoding="async" />
          </span>
        );
      })}
    </div>
  );
}

/** A cookbook in a grid: a 3-photo collage cover, name, number of entries. Plain text only. */
export function CookbookCard({
  book,
  tone = 'rose',
  'data-cy': dataCy = 'kitchen-cookbook',
}: {
  book: CookbookSummaryDto;
  /** Tint of the cover; the list alternates them. */
  tone?: 'rose' | 'peach';
  'data-cy'?: string;
}) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const titleId = useId();
  const urls = book.coverImageUrls.flatMap((url) => {
    const resolved = mediaUrl(url);
    return resolved ? [resolved] : [];
  });
  return (
    <article className={cx(styles.card, tone === 'peach' && styles.peach)} aria-labelledby={titleId} data-cy={dataCy} data-cookbook-id={book.id}>
      <Collage urls={urls.slice(0, COLLAGE)} dataCy={dataCy} />
      <div className={styles.body}>
        <h3 id={titleId} className={styles.title} data-cy={`${dataCy}-title`}>
          <Link to={paths.cookbook(lang, book.id)} className={styles.link} data-cy={`${dataCy}-open`}>
            {book.name}
          </Link>
        </h3>
        <p className={styles.muted} data-cy={`${dataCy}-count`}>
          {t('kitchen.cookbooks.entries', { count: book.entryCount })}
        </p>
        {book.description ? <p className={styles.description}>{book.description}</p> : null}
      </div>
    </article>
  );
}
