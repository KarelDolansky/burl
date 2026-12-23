import js from '@eslint/js';
import reactHooks from 'eslint-plugin-react-hooks';
import reactRefresh from 'eslint-plugin-react-refresh';
import globals from 'globals';
import tseslint from 'typescript-eslint';

export default tseslint.config(
  {
    ignores: [
      '**/dist/**',
      '**/coverage/**',
      '**/bin/**',
      '**/obj/**',
      'artifacts/**',
      'src/Burl.Web/src/api/schema.d.ts',
    ],
  },
  js.configs.recommended,
  ...tseslint.configs.strictTypeChecked,
  {
    languageOptions: {
      parserOptions: {
        projectService: { allowDefaultProject: ['*.js'] },
        tsconfigRootDir: import.meta.dirname,
      },
    },
  },
  {
    // Build config and scripts run in Node; they have their own tsconfig, which the project service does not discover.
    files: [
      'src/Burl.Web/vite.config.ts',
      'src/Burl.Web/playwright.config.ts',
      'src/Burl.Web/playwright.screenshots.config.ts',
      'src/Burl.Web/scripts/**/*.ts',
    ],
    languageOptions: {
      parserOptions: { projectService: false, project: './src/Burl.Web/tsconfig.node.json' },
    },
  },
  {
    // E2E tests run in Node and pass callbacks to the browser (evaluate), so their tsconfig adds the DOM library.
    // Unit tests that run git are in the same project for its Node types.
    files: ['src/Burl.Web/e2e/**/*.ts', 'src/Burl.Web/src/**/*.git.test.ts'],
    languageOptions: {
      parserOptions: { projectService: false, project: './src/Burl.Web/tsconfig.e2e.json' },
    },
  },
  {
    // Playwright fixtures take their dependencies as a destructured first parameter, which may be empty.
    files: ['src/Burl.Web/e2e/**/*.ts'],
    rules: { 'no-empty-pattern': ['error', { allowObjectPatternsAsParameters: true }] },
  },
  {
    files: ['**/*.js', '**/*.mjs'],
    ...tseslint.configs.disableTypeChecked,
  },
  {
    files: ['src/Burl.Web/src/**/*.{ts,tsx}'],
    languageOptions: { globals: globals.browser },
    plugins: { 'react-hooks': reactHooks, 'react-refresh': reactRefresh },
    rules: {
      ...reactHooks.configs.recommended.rules,
      // Reports components that React Compiler would skip (e.g. TanStack Virtual). Burl does not use the compiler.
      'react-hooks/incompatible-library': 'off',
      'react-refresh/only-export-components': ['warn', { allowConstantExport: true }],
    },
  },
);
