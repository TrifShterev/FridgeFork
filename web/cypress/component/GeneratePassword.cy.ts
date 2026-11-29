// features/auth/generatePassword: the password an admin hands over. A pure helper, tested without mount: 16 characters,
// at least one upper-case letter, lower-case letter, digit and symbol (the server policy, passwordMeetsRules), none of the
// look-alikes 0 O 1 l I, and different every time. Owner: qa-test.
import { generatePassword, GENERATED_PASSWORD_LENGTH } from '../../src/features/auth/generatePassword';
import { passwordMeetsRules } from '../../src/features/auth/passwordRules';

const ITERATIONS = 500;

describe('generatePassword', () => {
  it('is 16 characters with every character class and no look-alike, over many runs', () => {
    expect(GENERATED_PASSWORD_LENGTH).to.equal(16);
    for (let i = 0; i < ITERATIONS; i++) {
      const password = generatePassword();
      expect(password, 'length').to.have.length(16);
      expect(password, 'upper').to.match(/[A-Z]/);
      expect(password, 'lower').to.match(/[a-z]/);
      expect(password, 'digit').to.match(/[0-9]/);
      expect(password, 'symbol').to.match(/[^A-Za-z0-9]/);
      expect(password, 'ambiguous').to.not.match(/[0O1lI]/);
      expect(passwordMeetsRules(password), password).to.equal(true);
    }
  });

  it('does not repeat', () => {
    const seen = new Set<string>();
    for (let i = 0; i < ITERATIONS; i++) seen.add(generatePassword());
    expect(seen.size).to.equal(ITERATIONS);
  });
});
