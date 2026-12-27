// Builds the Pose Lab (lab.html) as one self-contained file:
//   npm run lab:build   →  dist-lab/lab.html
// The script is inlined so the page can be hosted as a single document.
import { defineConfig, type Plugin } from "vite";

function inlineEntry(): Plugin {
  return {
    name: "inline-entry",
    enforce: "post",
    generateBundle(_opts, bundle) {
      const html = Object.values(bundle).find((f) => f.type === "asset" && f.fileName.endsWith(".html"));
      if (!html || html.type !== "asset") return;
      let source = String(html.source);
      for (const [name, chunk] of Object.entries(bundle)) {
        if (chunk.type !== "chunk") continue;
        const code = chunk.code.replace(/<\/script/g, "<\\/script");
        source = source.replace(
          new RegExp(`<script type="module"[^>]*src="[^"]*${name.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}"[^>]*></script>`),
          () => `<script type="module">${code}</script>`,
        );
        delete bundle[name];
      }
      html.source = source;
    },
  };
}

export default defineConfig({
  root: ".",
  plugins: [inlineEntry()],
  build: {
    outDir: "dist-lab",
    target: "es2022",
    modulePreload: false,
    rollupOptions: { input: "lab.html", output: { inlineDynamicImports: true } },
  },
});
