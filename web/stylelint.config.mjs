/** @type {import('stylelint').Config} */
export default {
  extends: ['stylelint-config-standard', 'stylelint-config-css-modules'],
  rules: {
    // Colours come only from design tokens (CSS variables in src/ui/tokens.css).
    'color-no-hex': true,
    'color-named': 'never',
    'function-disallowed-list': ['rgb', 'rgba', 'hsl', 'hsla', 'hwb', 'lab', 'lch', 'oklab', 'oklch', 'color'],
    // CSS Modules class names are camelCase so they read well as styles.fooBar.
    'selector-class-pattern': [
      '^[a-z][a-zA-Z0-9]*$',
      { message: 'CSS Module class names must be camelCase' },
    ],
    'custom-property-pattern': [
      '^ff-[a-z0-9]+(-[a-z0-9]+)*$',
      { message: 'Design tokens are named --ff-<group>-<name>' },
    ],
    'keyframes-name-pattern': '^[a-z][a-zA-Z0-9]*$',
    'value-keyword-case': ['lower', { camelCaseSvgKeywords: true, ignoreProperties: ['font-family', '/^--ff-font/'] }],
  },
  overrides: [
    {
      files: ['src/ui/tokens.css'],
      rules: {
        'color-no-hex': null,
        'color-named': null,
        'function-disallowed-list': null,
      },
    },
  ],
};
