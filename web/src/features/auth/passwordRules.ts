import type { TFunction } from 'i18next';

export const PASSWORD_MIN_LENGTH = 10;
export const PASSWORD_MAX_LENGTH = 128;

export type PasswordRuleId = 'length' | 'upper' | 'lower' | 'digit' | 'symbol';

export const PASSWORD_RULE_IDS: readonly PasswordRuleId[] = ['length', 'upper', 'lower', 'digit', 'symbol'];

/** Mirrors the server policy (ASP.NET Core Identity): 10-128 characters, upper, lower, digit, symbol. */
export function checkPasswordRules(password: string): Record<PasswordRuleId, boolean> {
  return {
    length: password.length >= PASSWORD_MIN_LENGTH && password.length <= PASSWORD_MAX_LENGTH,
    upper: /\p{Lu}/u.test(password),
    lower: /\p{Ll}/u.test(password),
    digit: /[0-9]/.test(password),
    symbol: /[^\p{L}\p{N}]/u.test(password),
  };
}

export function passwordMeetsRules(password: string): boolean {
  const result = checkPasswordRules(password);
  return PASSWORD_RULE_IDS.every((id) => result[id]);
}

// Identity error codes that appear inside the server's validation messages -> the rule they break.
type PasswordErrorKey = PasswordRuleId | 'tooLong' | 'unique';

const CODE_TO_RULE: readonly (readonly [code: string, rule: PasswordErrorKey])[] = [
  ['PasswordTooShort', 'length'],
  ['PasswordTooLong', 'tooLong'],
  ['PasswordRequiresUpper', 'upper'],
  ['PasswordRequiresLower', 'lower'],
  ['PasswordRequiresDigit', 'digit'],
  ['PasswordRequiresNonAlphanumeric', 'symbol'],
  ['PasswordRequiresUniqueChars', 'unique'],
];

/**
 * Turns the server's `newPassword` validation messages into translated sentences.
 * The server text is only matched against Identity codes and never shown. Unknown messages
 * collapse into one generic translated line.
 */
export function describePasswordErrors(t: TFunction, messages: readonly string[]): string[] {
  const found = new Set<PasswordErrorKey>();
  let unknown = false;
  for (const message of messages) {
    const matches = CODE_TO_RULE.filter(([code]) => message.includes(code));
    if (matches.length === 0) unknown = true;
    for (const [, rule] of matches) found.add(rule);
  }
  const lines: string[] = [];
  for (const rule of found) lines.push(t(`auth.passwordErrors.${rule}`));
  if (unknown || lines.length === 0) lines.push(t('auth.passwordErrors.generic'));
  return lines;
}
