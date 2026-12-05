import { useQueryClient } from '@tanstack/react-query';
import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetAdminRetailerQueryKey,
  getListAdminRetailersQueryKey,
  useCreateRetailer,
  useUpdateRetailer,
} from '../../../api/generated/endpoints/admin/admin';
import type { AdminRetailerDto } from '../../../api/generated/model/adminRetailerDto';
import { Language } from '../../../api/generated/model/language';
import { RetailerKind } from '../../../api/generated/model/retailerKind';
import type { RetailerWriteRequest } from '../../../api/generated/model/retailerWriteRequest';
import { RetailerVisibility } from '../../../api/generated/model/retailerVisibility';
import { isApiError } from '../../../api/problem';
import { useLanguage } from '../../../i18n/useLanguage';
import { buttonClasses } from '../../../ui/Button/buttonClasses';
import { Button } from '../../../ui/Button/Button';
import { Checkbox } from '../../../ui/Checkbox/Checkbox';
import { Input } from '../../../ui/Input/Input';
import { Select } from '../../../ui/Select/Select';
import { useToast } from '../../../ui/Toast/toastContext';
import { countryOptions } from '../../auth/signup/countries';
import adminStyles from '../Admin.module.css';
import userStyles from '../AdminUsers.module.css';
import { describeRetailerError } from './retailerErrors';
import {
  CODE_PATTERN,
  homeUrlError,
  MAX_CODE_LENGTH,
  MAX_NAME_LENGTH,
  MAX_SORT_ORDER,
  MAX_URL_LENGTH,
  sampleLink,
  templateError,
  type HomeUrlError,
  type TemplateError,
} from './retailerRules';
import styles from './Retailers.module.css';

type FieldKey = 'form' | 'code' | 'name' | 'country' | 'sortOrder' | 'homeUrl' | 'searchUrlTemplate' | 'productUrlTemplate';
type FieldErrors = Partial<Record<FieldKey, string>>;

export interface RetailerFormProps {
  /** The retailer being edited; without it the form creates one. */
  retailer?: AdminRetailerDto;
  onSaved: (saved: AdminRetailerDto) => void;
}

const LANGUAGES = [Language.bg, Language.en, Language.fi] as const;

/** Create or edit a retailer. Inline validation mirrors the server's URL rules; "Test link" opens a sample search by hand. */
export function RetailerForm({ retailer, onSaved }: RetailerFormProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const create = useCreateRetailer();
  const update = useUpdateRetailer();
  const [code, setCode] = useState(retailer?.code ?? '');
  const [name, setName] = useState(retailer?.name ?? '');
  const [country, setCountry] = useState(retailer?.countryCode ?? '');
  const [kind, setKind] = useState<RetailerKind>(retailer?.kind ?? RetailerKind.consumer);
  const [visibility, setVisibility] = useState<RetailerVisibility>(retailer?.visibility ?? RetailerVisibility.public);
  const [isEnabled, setIsEnabled] = useState(retailer?.isEnabled ?? true);
  const [sortOrder, setSortOrder] = useState(retailer ? String(retailer.sortOrder) : '');
  const [homeUrl, setHomeUrl] = useState(retailer?.homeUrl ?? '');
  const [searchTemplate, setSearchTemplate] = useState(retailer?.searchUrlTemplate ?? '');
  const [productTemplate, setProductTemplate] = useState(retailer?.productUrlTemplate ?? '');
  const [searchLanguage, setSearchLanguage] = useState<Language>(retailer?.searchLanguage ?? Language.en);
  const [errors, setErrors] = useState<FieldErrors>({});
  const pending = create.isPending || update.isPending;

  const urlText = (error: HomeUrlError | TemplateError) => t(`admin.retailers.errors.url.${error}`);
  const test = sampleLink(searchTemplate, homeUrl, t('admin.retailers.form.sampleTerm'));

  const validate = (): FieldErrors => {
    const next: FieldErrors = {};
    if (code.trim() === '' || code.trim().length > MAX_CODE_LENGTH || !CODE_PATTERN.test(code.trim())) next.code = t('admin.retailers.errors.code');
    if (name.trim() === '' || name.trim().length > MAX_NAME_LENGTH) next.name = t('admin.retailers.errors.name');
    if (country === '') next.country = t('admin.retailers.errors.country');
    if (sortOrder.trim() !== '') {
      const value = Number(sortOrder);
      if (!Number.isInteger(value) || value < 0 || value > MAX_SORT_ORDER) next.sortOrder = t('admin.retailers.errors.sortOrder', { max: MAX_SORT_ORDER });
    }
    const home = homeUrlError(homeUrl);
    if (home !== null) next.homeUrl = urlText(home);
    else if (homeUrl.trim().length > MAX_URL_LENGTH) next.homeUrl = t('admin.retailers.errors.urlLength', { max: MAX_URL_LENGTH });
    const search = templateError(searchTemplate, homeUrl);
    if (search !== null) next.searchUrlTemplate = urlText(search);
    if (productTemplate.trim() !== '') {
      const product = templateError(productTemplate, homeUrl);
      if (product !== null) next.productUrlTemplate = urlText(product);
    }
    return next;
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const next = validate();
    setErrors(next);
    if (Object.keys(next).length > 0) return;

    const data: RetailerWriteRequest = {
      code: code.trim(),
      name: name.trim(),
      countryCode: country,
      kind,
      visibility,
      isEnabled,
      sortOrder: sortOrder.trim() === '' ? null : Number(sortOrder),
      homeUrl: homeUrl.trim(),
      searchUrlTemplate: searchTemplate.trim(),
      productUrlTemplate: productTemplate.trim() === '' ? null : productTemplate.trim(),
      searchLanguage,
    };
    const handlers = {
      onSuccess: (saved: AdminRetailerDto) => {
        toast.show({ message: t(retailer ? 'admin.retailers.updated' : 'admin.retailers.created'), tone: 'success', 'data-cy': 'admin-retailers-saved-toast' });
        void queryClient.invalidateQueries({ queryKey: getListAdminRetailersQueryKey() });
        if (retailer) void queryClient.invalidateQueries({ queryKey: getGetAdminRetailerQueryKey(retailer.id) });
        onSaved(saved);
      },
      onError: (failure: unknown) => {
        if (isApiError(failure) && failure.status === 409 && failure.problem.code === 'retailer-code-taken') {
          setErrors({ code: t('admin.retailers.errors.codeTaken') });
        } else if (isApiError(failure) && failure.status === 400 && failure.problem.errors) {
          const out: FieldErrors = {};
          for (const field of Object.keys(failure.problem.errors)) {
            const key = field.toLowerCase();
            if (key.includes('searchurl')) out.searchUrlTemplate = t('admin.retailers.errors.serverTemplate');
            else if (key.includes('producturl')) out.productUrlTemplate = t('admin.retailers.errors.serverTemplate');
            else if (key.includes('homeurl')) out.homeUrl = t('admin.retailers.errors.serverHome');
            else if (key.includes('code')) out.code = t('admin.retailers.errors.code');
            else if (key.includes('name')) out.name = t('admin.retailers.errors.name');
          }
          setErrors(Object.keys(out).length > 0 ? out : { form: describeRetailerError(t, failure) });
        } else setErrors({ form: describeRetailerError(t, failure) });
      },
    };
    if (retailer) update.mutate({ id: retailer.id, data }, handlers);
    else create.mutate({ data }, handlers);
  };

  const countries = countryOptions(lang, t('admin.retailers.form.chooseCountry'));
  const set = (setter: (value: string) => void) => (event: { target: { value: string } }) => {
    setter(event.target.value);
  };

  return (
    <form className={userStyles.form} onSubmit={submit} noValidate data-cy="admin-retailers-form">
      <div className={styles.formGrid}>
        <Input
          label={t('admin.retailers.form.code')}
          hint={t('admin.retailers.form.codeHint')}
          value={code}
          onChange={set(setCode)}
          maxLength={MAX_CODE_LENGTH}
          autoComplete="off"
          required
          {...(errors.code ? { error: errors.code } : {})}
          data-cy="admin-retailers-code"
        />
        <Input
          label={t('admin.retailers.form.name')}
          value={name}
          onChange={set(setName)}
          maxLength={MAX_NAME_LENGTH}
          autoComplete="off"
          required
          {...(errors.name ? { error: errors.name } : {})}
          data-cy="admin-retailers-name"
        />
        <Select
          label={t('admin.retailers.form.country')}
          value={country}
          options={countries}
          onChange={set(setCountry)}
          required
          {...(errors.country ? { error: errors.country } : {})}
          data-cy="admin-retailers-country"
        />
        <Select
          label={t('admin.retailers.form.searchLanguage')}
          hint={t('admin.retailers.form.searchLanguageHint')}
          value={searchLanguage}
          options={LANGUAGES.map((value) => ({ value, label: t(`language.${value}`) }))}
          onChange={(event) => {
            setSearchLanguage(LANGUAGES.find((value) => value === event.target.value) ?? Language.en);
          }}
          data-cy="admin-retailers-search-language"
        />
        <Select
          label={t('admin.retailers.form.kind')}
          value={kind}
          options={[RetailerKind.consumer, RetailerKind.wholesale].map((value) => ({ value, label: t(`shoppingBasket.kind.${value}`) }))}
          onChange={(event) => {
            setKind(event.target.value === RetailerKind.wholesale ? RetailerKind.wholesale : RetailerKind.consumer);
          }}
          data-cy="admin-retailers-kind"
        />
        <Select
          label={t('admin.retailers.form.visibility')}
          hint={t('admin.retailers.form.visibilityHint')}
          value={visibility}
          options={[RetailerVisibility.public, RetailerVisibility.restricted].map((value) => ({
            value,
            label: t(`admin.retailers.visibility.${value}`),
          }))}
          onChange={(event) => {
            setVisibility(event.target.value === RetailerVisibility.restricted ? RetailerVisibility.restricted : RetailerVisibility.public);
          }}
          data-cy="admin-retailers-visibility"
        />
        <Input
          label={t('admin.retailers.form.sortOrder')}
          hint={t('admin.retailers.form.sortOrderHint')}
          type="number"
          inputMode="numeric"
          min={0}
          max={MAX_SORT_ORDER}
          value={sortOrder}
          onChange={set(setSortOrder)}
          {...(errors.sortOrder ? { error: errors.sortOrder } : {})}
          data-cy="admin-retailers-sort-order"
        />
        <Checkbox
          checked={isEnabled}
          onChange={setIsEnabled}
          label={t('admin.retailers.form.enabled')}
          description={t('admin.retailers.form.enabledHint')}
          data-cy="admin-retailers-enabled"
        />
        <Input
          className={styles.wide}
          label={t('admin.retailers.form.homeUrl')}
          hint={t('admin.retailers.form.homeUrlHint')}
          type="url"
          value={homeUrl}
          onChange={set(setHomeUrl)}
          maxLength={MAX_URL_LENGTH}
          autoComplete="off"
          required
          {...(errors.homeUrl ? { error: errors.homeUrl } : {})}
          data-cy="admin-retailers-home-url"
        />
        <Input
          className={styles.wide}
          label={t('admin.retailers.form.searchTemplate')}
          hint={t('admin.retailers.form.templateHint')}
          value={searchTemplate}
          onChange={set(setSearchTemplate)}
          maxLength={MAX_URL_LENGTH}
          autoComplete="off"
          required
          {...(errors.searchUrlTemplate ? { error: errors.searchUrlTemplate } : {})}
          data-cy="admin-retailers-search-template"
        />
        <div className={`${styles.wide} ${styles.testRow}`}>
          {test === null ? (
            <Button variant="outline" size="md" disabled data-cy="admin-retailers-test-link">
              {t('admin.retailers.form.testLink')}
            </Button>
          ) : (
            <a
              className={buttonClasses({ variant: 'outline', size: 'md' })}
              href={test}
              target="_blank"
              rel="noopener noreferrer"
              data-cy="admin-retailers-test-link"
            >
              {t('admin.retailers.form.testLink')}
            </a>
          )}
          <span className={adminStyles.hint}>{t('admin.retailers.form.testLinkHint')}</span>
        </div>
        <Input
          className={styles.wide}
          label={t('admin.retailers.form.productTemplate')}
          hint={t('admin.retailers.form.productTemplateHint')}
          value={productTemplate}
          onChange={set(setProductTemplate)}
          maxLength={MAX_URL_LENGTH}
          autoComplete="off"
          {...(errors.productUrlTemplate ? { error: errors.productUrlTemplate } : {})}
          data-cy="admin-retailers-product-template"
        />
      </div>
      {errors.form ? (
        <p className={userStyles.formError} role="alert" data-cy="admin-retailers-error">
          {errors.form}
        </p>
      ) : null}
      <div className={userStyles.formActions}>
        <Button type="submit" variant="primary" size="md" loading={pending} data-cy="admin-retailers-submit">
          {t('admin.retailers.form.submit')}
        </Button>
      </div>
    </form>
  );
}
