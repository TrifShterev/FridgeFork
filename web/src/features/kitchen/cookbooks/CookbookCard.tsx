import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { mediaUrl } from '../../../api/http';
import type { CookbookSummaryDto } from '../../../api/generated/model/cookbookSummaryDto';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { BookIcon } from '../../../ui/Icon/icons';
import styles from '../Kitchen.module.css';

/** A cookbook in a grid: cover (or a tinted tile), name, number of entries. Plain text only. */
export function CookbookCard({ book, 'data-cy': dataCy = 'kitchen-cookbook' }: { book: CookbookSummaryDto; 'data-cy'?: string }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const titleId = useId();
  const cover = mediaUrl(book.coverImageUrl);
  return (
    <article className={styles.bookCard} aria-labelledby={titleId} data-cy={dataCy} data-cookbook-id={book.id}>
      <div className={styles.bookCover} data-cy={`${dataCy}-cover`}>
        {cover ? <img className={styles.bookCoverImage} src={cover} alt="" loading="lazy" decoding="async" /> : <BookIcon size={40} />}
      </div>
      <div className={styles.bookBody}>
        <h3 id={titleId} className={styles.bookTitle} data-cy={`${dataCy}-title`}>
          <Link to={paths.cookbook(lang, book.id)} className={styles.bookLink} data-cy={`${dataCy}-open`}>
            {book.name}
          </Link>
        </h3>
        <p className={styles.muted} data-cy={`${dataCy}-count`}>
          {t('kitchen.cookbooks.entries', { count: book.entryCount })}
        </p>
        {book.description ? <p className={styles.bookDescription}>{book.description}</p> : null}
      </div>
    </article>
  );
}
