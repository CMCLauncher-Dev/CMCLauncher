// Resolve the saved preference before the stylesheet paints the page.
(() => {
  const key = 'cmclauncher.theme';
  const system = window.matchMedia('(prefers-color-scheme: dark)');
  const root = document.documentElement;
  const bar = document.querySelector('meta[name="theme-color"]');

  function restore() {
    try {
      const saved = localStorage.getItem(key);
      return saved === 'light' || saved === 'dark' ? saved : 'system';
    } catch {
      return 'system';
    }
  }

  function apply(mode) {
    const scheme = mode === 'system' ? (system.matches ? 'dark' : 'light') : mode;
    root.dataset.theme = mode;
    root.dataset.scheme = scheme;
    bar.content = scheme === 'dark' ? '#0b1321' : '#ffffff';
  }

  apply(restore());
  system.addEventListener('change', () => {
    if (root.dataset.theme === 'system') apply('system');
  });

  document.addEventListener('DOMContentLoaded', () => {
    const select = document.querySelector('#theme');
    select.value = root.dataset.theme;
    select.parentElement.hidden = false;
    select.addEventListener('change', () => {
      apply(select.value);
      try {
        localStorage.setItem(key, select.value);
      } catch {
        // Keep the selection for this page when storage is unavailable.
      }
    });
    function sync() {
      apply(restore());
      select.value = root.dataset.theme;
    }
    window.addEventListener('storage', event => {
      if (event.key === key || event.key === null) sync();
    });
    window.addEventListener('pageshow', event => {
      if (event.persisted) sync();
    });
  });
})();
