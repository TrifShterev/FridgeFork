import type { i18n as I18n, TFunction } from 'i18next';
import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import type { KitchenMenuDto } from '../../api/generated/model/kitchenMenuDto';
import { cuisineName } from '../../lib/cuisine';

/** A menu's own name, else the title of its theme ("Italian menu"), else "Untitled menu". Plain text only. */
export function menuTitleOf(t: TFunction, i18n: I18n, menu: Pick<KitchenMenuDto, 'name' | 'theme'>): string {
  const name = menu.name?.trim() ?? '';
  if (name !== '') return name;
  return menu.theme === null ? t('dashboard.menuUntitled') : t('results.menuTitle', { cuisine: cuisineName(i18n, t, menu.theme) });
}

/** `menuTitleOf` bound to the current language. */
export function useMenuTitle(): (menu: Pick<KitchenMenuDto, 'name' | 'theme'>) => string {
  const { t, i18n } = useTranslation();
  return useCallback((menu) => menuTitleOf(t, i18n, menu), [i18n, t]);
}

/** Lower-cased and without accents, for the picker filter (Cyrillic and Finnish letters survive). */
export function foldText(text: string): string {
  return text.normalize('NFD').replace(/\p{M}/gu, '').toLocaleLowerCase();
}
