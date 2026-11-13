import { defineConfig, loadEnv } from "vite";
import react from "@vitejs/plugin-react";
import { viteStaticCopy } from "vite-plugin-static-copy";

const cesiumBuild = "node_modules/cesium/Build/Cesium";
const cesiumCopyRoot = "cesiumStatic";
// vite-plugin-static-copy keeps the source directory tree under its
// destination, so this is the directory that actually contains Assets,
// Workers, Widgets and ThirdParty at runtime.
const cesiumBaseUrl = `${cesiumCopyRoot}/${cesiumBuild}`;

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, ".", "");
  const apiTarget = env.VITE_API_PROXY_TARGET || "http://localhost:5080";
  return {
  define: {
    CESIUM_BASE_URL: JSON.stringify(`/${cesiumBaseUrl}`),
  },
  plugins: [
    react(),
    viteStaticCopy({
      targets: ["Workers", "ThirdParty", "Assets", "Widgets"].map((directory) => ({
        src: `${cesiumBuild}/${directory}`,
        dest: cesiumCopyRoot,
      })),
    }),
  ],
  server: {
    port: 5173,
    proxy: {
      "/api": apiTarget,
      "/hubs": {
        target: apiTarget,
        ws: true,
      },
    },
  },
  };
});

