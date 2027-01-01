import adapter from '@sveltejs/adapter-static';
import { sveltekit } from '@sveltejs/kit/vite';
import { defineConfig, loadEnv } from 'vite';

const env = loadEnv('production', '.', '');
const rawBasePath = env.SITE_BASE_PATH;
const trimmedBasePath = rawBasePath?.trim().replace(/\/+$/, '');
const basePath: '' | `/${string}` =
  trimmedBasePath === undefined
    ? '/KotobaSenpai'
    : trimmedBasePath === ''
      ? ''
      : trimmedBasePath.startsWith('/')
        ? `/${trimmedBasePath.slice(1)}`
        : `/${trimmedBasePath}`;

export default defineConfig({
  plugins: [sveltekit({
    compilerOptions: {
      runes: ({ filename }) => filename.split(/[/\\]/).includes('node_modules') ? undefined : true
    },
    adapter: adapter(),
    paths: { base: basePath, relative: false }
  })]
});
