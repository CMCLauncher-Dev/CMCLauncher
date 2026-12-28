// 脚本不可用时保持导航可见，仅在脚本运行后启用折叠菜单。
// Keep navigation visible when scripts are disabled or unavailable.
const toggle = document.querySelector('.menu-toggle');
const navigation = document.querySelector('#main-nav');

if (toggle && navigation) {
  const compact = window.matchMedia('(max-width: 960px)');
  const setOpen = (open) => {
    toggle.setAttribute('aria-expanded', String(open));
    navigation.hidden = compact.matches && !open;
  };
  const syncLayout = () => {
    toggle.hidden = !compact.matches;
    setOpen(false);
  };

  toggle.addEventListener('click', () => setOpen(navigation.hidden));
  navigation.addEventListener('click', (event) => {
    if (compact.matches && event.target.closest('a')) {
      toggle.focus();
      setOpen(false);
    }
  });
  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape' && compact.matches && !navigation.hidden) {
      toggle.focus();
      setOpen(false);
    }
  });
  if (compact.addEventListener) compact.addEventListener('change', syncLayout);
  else compact.addListener(syncLayout);

  syncLayout();
}

// Leave the verified static links in place if a release is incomplete or unavailable.
async function refreshDownloads(beta) {
  const prefix = beta ? 'beta-' : '';
  const exe = document.querySelector(`[data-build="${prefix}exe"]`);
  const zip = document.querySelector(`[data-build="${prefix}zip"]`);
  if (!exe || !zip) return;

  try {
    const endpoint = 'https://api.github.com/repos/CMCLauncher-Dev/CMCLauncher/releases';
    const response = await fetch(endpoint + (beta ? '?per_page=50' : '/latest'));
    if (!response.ok) return;
    const data = await response.json();
    const releases = beta ? data.filter(item => item.prerelease && !item.draft) : [data];
    for (const { assets } of releases) {
      const exeAsset = assets.find(item => /^CMCLauncher-[0-9][\w.-]*-win-x64\.exe$/.test(item.name));
      if (!exeAsset) continue;
      const archive = assets.find(item => item.name === exeAsset.name.replace(/\.exe$/, '.zip'));
      if (!archive) continue;
      exe.href = exeAsset.browser_download_url;
      zip.href = archive.browser_download_url;
      const version = exeAsset.name.slice('CMCLauncher-'.length, -'-win-x64.exe'.length);
      document.querySelector(`[data-${prefix}version]`).textContent = 'v' + version;
      break;
    }
  } catch {
    // GitHub may be unreachable or rate-limited.
  }
}

refreshDownloads(false);
refreshDownloads(true);
