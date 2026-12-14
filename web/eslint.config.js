import eslintReact from "@eslint-react/eslint-plugin";
import js from "@eslint/js";
import { defineConfig } from "eslint/config";
import reactHooks from "eslint-plugin-react-hooks";
import tseslint from "typescript-eslint";

// The rules of the kit (eolent-react's eslint.config.js), so the screens are held here to what they were held to in the kit.
// Decision 3 of eolent-react's docs/plans/design-system-seam.md: a screen takes its look from the parts of the @eolent/ui contract only, so a company's implementation of the
// contract restyles it. In the sources of the package a className, class or style attribute and an import of Tailwind, tailwind-merge or class-variance-authority fail; tests are exempt.
export const contractOnlyFiles = ["src/**/*.{ts,tsx}"];
export const contractOnlyIgnores = ["**/*.test.{ts,tsx}"];

export default defineConfig(
    // Generated files (the API types) are the generator's output: they are checked by regenerating them (pnpm api:check), not by lint rules.
    {
        ignores: [
            "**/dist/**",
            "**/node_modules/**",
            "**/generated/**",
            ".changeset/**",
            "pnpm-lock.yaml",
            "openapi/**",
        ],
    },
    js.configs.recommended,
    tseslint.configs.strictTypeChecked,
    tseslint.configs.stylisticTypeChecked,
    // React: the rules of hooks and the React Compiler checks from the React team, and the type-aware component rules of ESLint React (its own hooks rules are off where the React team's plugin covers them).
    { files: ["**/*.{ts,tsx}"], ...reactHooks.configs.flat["recommended-latest"] },
    { files: ["**/*.{ts,tsx}"], ...eslintReact.configs["recommended-type-checked"] },
    { files: ["**/*.{ts,tsx}"], ...eslintReact.configs["disable-conflict-eslint-plugin-react-hooks"] },
    { files: ["**/*.{ts,tsx}"], ...eslintReact.configs["disable-naming-convention"] },
    {
        files: ["**/*.{ts,tsx}"],
        rules: {
            // These repeat rules of eslint-plugin-react-hooks, which is the reference for them; one finding is reported once.
            "@eslint-react/exhaustive-deps": "off",
            "@eslint-react/purity": "off",
            "@eslint-react/set-state-in-effect": "off",
        },
    },
    {
        languageOptions: {
            parserOptions: {
                // eslint.config.js is not part of a tsconfig; it is linted through the default project.
                projectService: { allowDefaultProject: ["*.config.js"] },
                tsconfigRootDir: import.meta.dirname,
            },
        },
    },
    // Plain JavaScript files (config and scripts) run in Node; the type-aware rules cannot know its globals.
    { files: ["**/*.js"], rules: { "no-undef": "off" } },
    { rules: { "@typescript-eslint/consistent-type-imports": "error" } },
    {
        files: contractOnlyFiles,
        ignores: contractOnlyIgnores,
        rules: {
            "no-restricted-syntax": [
                "error",
                {
                    selector: "JSXAttribute[name.name=/^(className|class|style)$/]",
                    message:
                        "Screens take their look from the parts of @eolent/ui (the kit's plan DS1, decision 3): use a part or a prop of one instead of a class or an inline style.",
                },
            ],
            "no-restricted-imports": [
                "error",
                {
                    patterns: [
                        {
                            regex: "^(tailwindcss|tailwind-merge|class-variance-authority)(/.*)?$",
                            message:
                                "Screens take their look from the parts of @eolent/ui (the kit's plan DS1, decision 3), not from a styling library.",
                        },
                    ],
                },
            ],
        },
    },
);
