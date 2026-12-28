# Privacy Policy

AI Usage Limits (`al-data-ai-usage`) runs entirely on your computer.

## What it reads

- The credential file that Claude Code keeps in your user profile, to obtain the access token
  it already holds.
- Your Codex limits, while the Codex source is on, by running the local `codex app-server` command
  of the Codex you have installed and reading its answer.
- The session logs that Codex keeps in your user profile, for the last rate-limit snapshot, when
  Codex itself does not answer.
- The Antigravity CLI's quota, only when you turn the Gemini source on, by running its local
  `agy usage --json` command and reading the numbers it prints.
- Your local Claude Code session logs, when you build the usage report, and once a day in the
  background to keep the report's history (see What it stores). With `report_history` set to
  `false` in the settings, only when you build the report.
- For the same report and its history, how many days Claude Code keeps its logs
  (`cleanupPeriodDays`), from the settings file of Claude Code in your user profile. Only that
  number is used; nothing else from the file goes into the report.

## Where data goes

- The Claude access token is sent to Anthropic's usage endpoint over HTTPS, in the same way
  Claude Code itself uses it. It is one of the two network requests the widget makes on its own.
- The other one gets Anthropic's public price list,
  `https://platform.claude.com/docs/en/about-claude/pricing.md`, and only when your Claude Code logs
  have a Claude model the widget knows no price for: each time you build the usage
  report, and at most once a day when its history is saved in the background. The request carries
  nothing about you or your usage: no token, no cookies, no model name, only the name of the app. As
  with any request, the server sees your IP address.
- When the Codex source is on, the widget runs the local `codex` command, which contacts OpenAI on
  your behalf with its own sign-in and names the widget and its version as the program asking. The
  widget does not make that call itself and never reads the Codex sign-in; it only reads the limits
  `codex` returns.
- When the Gemini source is on, the widget runs the local `agy` command, which contacts Google
  on your behalf with its own sign-in. The widget does not make that call itself and never reads
  the Antigravity sign-in; it only reads the quota `agy` prints.
- In the Store app, Check for updates asks the Microsoft Store whether a newer version exists,
  when you click it.
- The app sends nothing to the author or to any other party. There is no telemetry, no
  analytics, no crash reporting and no account. Feedback you choose to send is described under
  Contact.

## What it stores

- Settings, the last successful fetch and the generated report, in your local application
  data folder. Uninstalling the app removes them.
- The prices found in Anthropic's price list, `prices.json` in the same folder: the model names and
  prices from that page, the day they were found and the day of the last request. Uninstalling the
  Store app removes it, on the same terms as the history below.
- The history of the usage report, `history.json` in the same folder, so that the report keeps
  the days Claude Code has deleted from its logs. For each past day: the tokens, the number of
  messages, the time of the last reply and the estimated cost by session ID, project folder name,
  model and subagent type, and whether the day was saved complete. No session titles, prompts,
  replies, full paths, access token or account. The widget saves it once a day and each time you
  build the report, and keeps it until you delete the file. A history file the widget cannot read
  is renamed `history.bad.json` and kept the same way. Uninstalling the Store app removes it,
  unless that folder was already there from a build from source: then it stays until you delete
  it. With
  `report_history` set to `false` nothing is added to it; the report still shows what was saved
  before.
- Your browser remembers what you pick on the report page yourself: what it shows (tokens,
  estimated costs or both), the colors, and the rows, columns and values of Your table. The
  period, the project and the session are not kept. It stays until you clear the browser's site
  data; uninstalling the app does not remove it.

## Contact

The Feedback menu offers three ways to reach the author, and the app itself sends nothing in
any of them:

- **The feedback form** at <https://aldatalabs.com/ai-usage-monitor/feedback>, which needs no
  account. The menu opens it in your browser. The link carries the kind of report (bug
  or idea), the app version, Windows version, whether it is the Store app or a build from
  source, the skin and the language; they stay in your browser, shown and editable, and nothing
  is sent until you press Send. The email field is optional and used only to reply. The page is
  served by Cloudflare like the rest of the site, and the message arrives in our mailbox at
  Zoho; see <https://aldatalabs.com/privacy.html>.
- **Email** to <support@aldatalabs.com>. The menu copies the address to the clipboard,
  replacing what was there, and opens your mail program with the app version in the subject and
  the same version and environment lines in the draft; you send it, or not.
- **The issue tracker** of the source repository,
  <https://github.com/aldatalabs/al-data-ai-usage/issues>, which needs a GitHub account and is
  public.
