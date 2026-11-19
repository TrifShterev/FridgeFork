/** The "limit reached" toast text per kind of cap (My Kitchen adds custom menus and cookbooks to saved recipes and menus). */
export const LIMIT_MESSAGE_KEY = {
  recipe: 'saved.limitReachedRecipe',
  menu: 'saved.limitReachedMenu',
  customMenu: 'kitchen.errors.limitCustomMenu',
  cookbook: 'kitchen.errors.limitCookbook',
  fridge: 'saved.limitReachedFridge',
} as const;
