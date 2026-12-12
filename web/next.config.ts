import type { NextConfig } from "next";

const config: NextConfig = {
  output: "standalone",
  poweredByHeader: false,
  experimental: {
    cpus: 2,
    proxyClientMaxBodySize: "251mb",
    memoryBasedWorkersCount: true,
  },
};
export default config;
