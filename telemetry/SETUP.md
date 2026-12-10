# Setting up the telemetry receiver

WinGovernor sends nothing until you finish this and put the URL in the app, and it sends nothing from testers who have not opted in. The Sheet and script belong to **your own Google account**, so only you can read the data.

1. Sign in to your personal Gmail and create a project at [script.google.com](https://script.google.com).
2. Delete the sample code and paste in all of [`Code.gs`](Code.gs). Save. Choose the function `purgeOld` and press **Run** once: it creates a private Sheet named `WinGovernor telemetry` and logs its address.
3. Choose the function `installRetentionTrigger` and press **Run** once. Accept the permission prompt. This deletes telemetry and feedback older than 90 days every night.
4. Choose the function `sendTestAlert` and press **Run** once. Accept the permission prompt. You should get a test email; this is how new feedback reaches you.
5. Press **Deploy > New deployment > Web app**. Set **Execute as: Me** and **Who has access: Anyone**. Press **Deploy** and accept the prompts.
6. Copy the **Web app URL** (it ends in `/exec`) and give it to the maintainer, who sets `TelemetryService.Endpoint` and ships a release. Treat the URL as public: it can only add rows, never read them.

If **Anyone** is missing from step 5, your account is a school or work account that blocks it. Use a personal Gmail instead.

## Checking it works

Run `curl.exe -sL -X POST -d "{}" "<your URL>"` in PowerShell. The reply should be `rejected`, which shows the script is live and refuses bad input.

## Limits

Google allows 30 simultaneous runs per account, far above what testers need. The script stops storing telemetry after 5,000 rows a day. Feedback has its own limit of 200 messages a day, and the app tells the tester when it is full. You get at most 20 feedback emails a day; later messages are still in the **Feedback** tab.

## After changing Code.gs

If the change added a permission (the feedback form did), run `sendTestAlert` once first to approve it. Then choose **Deploy > Manage deployments**, edit the deployment and select **New version**. Saving alone does not update the live URL.
