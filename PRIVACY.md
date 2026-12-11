# Privacy

WinGovernor shares no usage data unless you opt in. Without that, the only connection it makes on its own is the [update check](#update-checks). On first use, a screen asks two separate questions. You can change either answer any time under **Feedback & Privacy** (Ctrl+4).

## What is shared, if you opt in

**"Share health and usage data"**

| Event | Contents |
|---|---|
| Hardware profile | CPU model, thread count, RAM size, graphics and Wi-Fi adapter names, PC maker and model, Windows build and edition, display language, app version |
| Tweak and boost results | Which tweak or boost, apply or revert, success or not, and the type of any error |
| Crashes | The exception type and the names of the code methods involved. Error messages are not sent, because they can contain file paths |
| Daily usage | A count of how many times each feature was used that day |
| Hangs and slowdowns | That an app froze or was slowed down, and for how long. Without the next option, no app is named |

**"Also share app names"** adds the process name (for example `chrome.exe`) to the hang and slowdown events. It never includes a path or window title.

## Update checks

When WinGovernor starts, and about every six hours while it runs, it asks GitHub for the latest release. If that fails, it tries again after 15 minutes. It downloads an update only when you choose to install it. The request does not include your install ID or anything about your PC, but GitHub can see your IP address, as with any website. This check cannot be turned off in the app. See the [GitHub privacy statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).

## The Insider channel

Insiders are offered nightly builds, and sharing health and usage data is required to join. It sends the same events as above, with the nightly's version number. Sharing app names stays a separate choice. Turning sharing off returns you to the Stable channel.

## When you send feedback

The form on the **Feedback & Privacy** tab sends only when you press **Send**, and works even if sharing is off. It sends your message, its type, the app version, and, if you fill them in, your rating and your name or email. **Include PC details** adds the hardware profile from the table above; untick it to leave that out. If sharing is on, your install ID is included so the message can be matched with your crash reports.

After a crash, WinGovernor saves the error type, the code methods involved and the app version on your PC. The next time you open the window, the form is filled in with them. You can edit or delete the text, and nothing is sent unless you press **Send**.

Each message is also emailed to the maintainer's own Google account, up to a daily limit.

## What is never shared

Your PC name, Windows user name, serial numbers, IP address from the app, file paths, window titles, documents, browsing, or the exact times you use the app. The only exception is anything you type into the feedback form yourself.

## Where it goes and how long it stays

Events and feedback are sent to a private Google Sheet owned by the maintainer, [AaradhyaDT](https://github.com/AaradhyaDT). Rows older than 90 days are deleted automatically. The maintainer deletes feedback emails by hand. Sending is by HTTPS. Google hosts the sheet and receives the data under the [Google privacy policy](https://policies.google.com/privacy).

## Your install ID

Turning sharing on creates a random ID that links your events together. It is not derived from you or your PC. If you send feedback with a name or email, the maintainer can link that to your ID.

## Your choices

- **Turn it off:** switch off the toggle. This deletes anything waiting to be sent and your install ID.
- **See exactly what is sent:** press **See what's sent** on the Feedback & Privacy tab.
- **Delete what was already sent:** copy your install ID from that tab and ask the maintainer to delete its rows. For feedback, say roughly when you sent it.

If this policy changes what is collected, the consent screen appears again.
