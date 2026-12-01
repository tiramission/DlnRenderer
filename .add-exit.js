const fs = require('fs');
const p = 'src/DlnRenderer.App/MainWindow.xaml';
let t = fs.readFileSync(p, 'utf8');

const oldItems = [
  '            <NavigationView.MenuItems>',
  '                <NavigationViewItem',
  '                    Content="主页"',
  '                    Icon="Home"',
  '                    Tag="home" />',
  '                <NavigationViewItem',
  '                    Content="设置"',
  '                    Icon="Setting"',
  '                    Tag="settings" />',
  '            </NavigationView.MenuItems>'
].join('\n');

const newItems = [
  '            <NavigationView.MenuItems>',
  '                <NavigationViewItem',
  '                    Content="主页"',
  '                    Icon="Home"',
  '                    Tag="home" />',
  '                <NavigationViewItem',
  '                    Content="设置"',
  '                    Icon="Setting"',
  '                    Tag="settings" />',
  '            </NavigationView.MenuItems>',
  '',
  '            <!--',
  '                Quit at the bottom, where a navigation pane normally puts it. The same action exists',
  '                in the tray menu and on the settings page; this one is here because closing the window',
  '                only hides it to the tray, so without a visible control the app has no obvious way out.',
  '                It does not use Tag: that would route through the page-navigation handler.',
  '            -->',
  '            <NavigationView.FooterMenuItems>',
  '                <NavigationViewItem',
  '                    AutomationProperties.Name="退出应用"',
  '                    Content="退出应用"',
  '                    SelectsOnInvoked="False"',
  '                    Tag="exit"',
  '                    ToolTipService.ToolTip="停止播放并退出，不只是关闭窗口">',
  '                    <NavigationViewItem.Icon>',
  '                        <FontIcon Glyph="&#xE7E8;" />',
  '                    </NavigationViewItem.Icon>',
  '                </NavigationViewItem>',
  '            </NavigationView.FooterMenuItems>'
].join('\n');

if (!t.includes(oldItems)) { console.log('items not found'); process.exit(1); }
t = t.replace(oldItems, newItems);
fs.writeFileSync(p, t);
console.log('ok');
