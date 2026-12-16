// 在真实客户端的登录页用测试账号登录。配合 skill headless-browser 的脚本（下面的 $HB）：
//   DESKPAL_TEST_USER=e2e_alice12345 node $HB run tools/win-vm/examples/login.steps.mjs \
//     --connect http://127.0.0.1:9322 --target page=login
// 测试账号由 E2eHelper setup 注册（用户名在 .local/tmp/e2e/accounts.json），密码是它写死的测试值。
// 登录成功后登录窗口关闭、面板打开，是另一个页面：之后的检查另起一次，--target 换成 index.html?theme。
export default async ({ page }) => {
  const userName = process.env.DESKPAL_TEST_USER
  if (!userName) throw new Error('先设环境变量 DESKPAL_TEST_USER')
  // 宿主把已保存的服务器地址发给页面之后，才显示地址输入框（没保存过）或只读的一行（保存过）。
  await page.waitFor(() => document.querySelector('#login-server, .login-server'))
  if (await page.exists('#login-server')) {
    await page.fill('.address-input select', 'http://')
    await page.fill('#login-server', 'localhost:5180')
  }
  await page.fill('form input[required]:not([type=password])', userName)
  await page.fill('form input[type=password]', process.env.DESKPAL_TEST_PASSWORD ?? 'password123')
  await page.click('form button[type=submit]')
  return { submitted: userName }
}
