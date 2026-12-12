// Bundles src/extension.ts and its dependencies (vscode-languageclient) into dist/extension.js.
// Usage: node esbuild.mjs [--watch]
import * as esbuild from 'esbuild';

const watch = process.argv.includes('--watch');

const options = {
  entryPoints: ['src/extension.ts'],
  outfile: 'dist/extension.js',
  bundle: true,
  platform: 'node',
  format: 'cjs',
  target: 'node18',
  // azdata exists only inside Azure Data Studio (loaded with require at run time).
  external: ['vscode', 'azdata'],
  sourcemap: true,
  minify: !watch,
  logLevel: 'info',
};

if (watch) {
  const ctx = await esbuild.context(options);
  await ctx.watch();
} else {
  await esbuild.build(options);
}
