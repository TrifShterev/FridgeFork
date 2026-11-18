import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { useCreateMyCookbook } from '../../../api/generated/endpoints/me/me';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Textarea } from '../../../ui/Textarea/Textarea';
import { useToast } from '../../../ui/Toast/toastContext';
import { useInvalidateKitchen } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { MAX_COOKBOOK_DESCRIPTION, MAX_COOKBOOK_NAME } from './cookbookLimits';
import { useKitchenFailure } from '../useKitchenFailure';

/** Creates an empty cookbook (name and optional description), then opens it. */
export function CookbookCreateModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const create = useCreateMyCookbook();
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [submitted, setSubmitted] = useState(false);
  const nameError = submitted && name.trim() === '' ? t('kitchen.cookbooks.nameRequired') : undefined;

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    setSubmitted(true);
    if (name.trim() === '') return;
    const trimmed = description.trim();
    create.mutate(
      { data: { name: name.trim(), description: trimmed === '' ? null : trimmed, entries: [] } },
      {
        onSuccess: (book) => {
          invalidate('cookbooks');
          toast.show({ message: t('kitchen.cookbooks.created'), tone: 'success', 'data-cy': 'kitchen-cookbook-created-toast' });
          onClose();
          void navigate(paths.cookbook(lang, book.id));
        },
        onError: failed,
      },
    );
  };

  return (
    <Modal open onClose={onClose} title={t('kitchen.cookbooks.createTitle')} description={t('kitchen.cookbooks.createLead')} data-cy="kitchen-cookbook-create-dialog">
      <form className={styles.form} onSubmit={onSubmit} noValidate>
        <Input
          label={t('kitchen.cookbooks.name')}
          value={name}
          maxLength={MAX_COOKBOOK_NAME}
          onChange={(event) => {
            setName(event.target.value);
          }}
          {...(nameError ? { error: nameError } : {})}
          autoComplete="off"
          data-cy="kitchen-cookbook-create-name"
        />
        <Textarea
          label={t('kitchen.cookbooks.description')}
          value={description}
          maxLength={MAX_COOKBOOK_DESCRIPTION}
          onChange={(event) => {
            setDescription(event.target.value);
          }}
          data-cy="kitchen-cookbook-create-description"
        />
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-cookbook-create-cancel">
            {t('common.cancel')}
          </Button>
          <Button type="submit" variant="primary" size="lg" loading={create.isPending} data-cy="kitchen-cookbook-create-submit">
            {t('kitchen.cookbooks.createSubmit')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
