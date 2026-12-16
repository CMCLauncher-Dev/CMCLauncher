// 脚本不可用时保持导航可见，仅在脚本运行后启用折叠菜单。
// Keep navigation visible when scripts are disabled or unavailable.
const toggle = document.querySelector('.menu-toggle');
const navigation = document.querySelector('#main-nav');

if (toggle && navigation) {
  const compact = window.matchMedia('(max-width: 760px)');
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
