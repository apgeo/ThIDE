import { defineConfig, devices } from '@playwright/test';

// The page in the two engine families ThIDE embeds: Chromium (WebView2 on Windows) and WebKit
// (WebKitGTK on Linux, WKWebView on macOS). Headless Chromium draws WebGL2 with SwiftShader.
export default defineConfig({
  testDir: '.',
  testMatch: /.*\.spec\.mjs$/,
  timeout: 90_000,
  expect: { timeout: 20_000 },
  workers: 1,
  reporter: [['list']],
  use: { viewport: { width: 1000, height: 700 } },
  projects: [
    {
      name: 'chromium',
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1000, height: 700 },
        launchOptions: { args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader', '--ignore-gpu-blocklist'] },
      },
    },
    { name: 'webkit', use: { ...devices['Desktop Safari'], viewport: { width: 1000, height: 700 } } },
  ],
});
