import avocado from './presets/avocado.svg';
import broccoli from './presets/broccoli.svg';
import carrot from './presets/carrot.svg';
import cheese from './presets/cheese.svg';
import chefHat from './presets/chef-hat.svg';
import croissant from './presets/croissant.svg';
import egg from './presets/egg.svg';
import lemon from './presets/lemon.svg';
import mushroom from './presets/mushroom.svg';
import pepper from './presets/pepper.svg';
import strawberry from './presets/strawberry.svg';
import tomato from './presets/tomato.svg';

/** The preset ids the API accepts (`AvatarPresets.All` on the server). Order is the order of the picker. */
export const AVATAR_PRESET_IDS = [
  'tomato',
  'avocado',
  'carrot',
  'egg',
  'lemon',
  'mushroom',
  'pepper',
  'broccoli',
  'strawberry',
  'cheese',
  'croissant',
  'chef-hat',
] as const;

export type AvatarPresetId = (typeof AVATAR_PRESET_IDS)[number];

const PRESET_URLS: Record<AvatarPresetId, string> = {
  tomato,
  avocado,
  carrot,
  egg,
  lemon,
  mushroom,
  pepper,
  broccoli,
  strawberry,
  cheese,
  croissant,
  'chef-hat': chefHat,
};

/** Type guard for ids that come from the API as plain strings. */
export function isAvatarPresetId(id: string | null | undefined): id is AvatarPresetId {
  return id !== null && id !== undefined && Object.hasOwn(PRESET_URLS, id);
}

/** The asset URL of a preset, or undefined for an unknown id. */
export function avatarPresetUrl(id: string | null | undefined): string | undefined {
  return isAvatarPresetId(id) ? PRESET_URLS[id] : undefined;
}
