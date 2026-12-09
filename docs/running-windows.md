# Running on Windows 10/11

## 1. Install the .NET 10 SDK

```powershell
winget install Microsoft.DotNet.SDK.10
dotnet --version
```

## 2. Run it

```powershell
cd $HOME\util-project\temp-mail-server
dotnet run --project src\TempMail.Web
```

Open http://127.0.0.1:9000. SMTP listens on `127.0.0.1:2525`. Windows Firewall won't prompt you,
because the app only binds to loopback.

## 3. (Optional) Publish a standalone exe and start it at login

```powershell
dotnet publish src\TempMail.Web -c Release -r win-x64 --self-contained -o $env:LOCALAPPDATA\TempMailServer
# start it now
Start-Process "$env:LOCALAPPDATA\TempMailServer\TempMail.Web.exe" -WorkingDirectory "$env:LOCALAPPDATA\TempMailServer" -WindowStyle Hidden
# start it at every login
$a = New-ScheduledTaskAction -Execute "$env:LOCALAPPDATA\TempMailServer\TempMail.Web.exe" -WorkingDirectory "$env:LOCALAPPDATA\TempMailServer"
Register-ScheduledTask -TaskName "TempMailServer" -Action $a -Trigger (New-ScheduledTaskTrigger -AtLogOn) -RunLevel Limited
```

The database is created at `%LOCALAPPDATA%\TempMailServer\data\tempmail.db`, which is private to your user profile.

## 4. Test it

```powershell
Send-MailMessage -SmtpServer 127.0.0.1 -Port 2525 -From me@myapp.dev -To demo@tempmail.local `
  -Cc boss@tempmail.local -Subject "Hello" -Body "<b>It works</b>" -BodyAsHtml
```

(`Send-MailMessage` is deprecated but still works in Windows PowerShell 5.1 for local testing.)

## Receiving real email (optional)

To receive email from Gmail, Outlook or SendGrid, follow [receiving-real-email.md](receiving-real-email.md).
It uses your own domain → Cloudflare Email Routing or SendGrid Inbound Parse → an HTTPS tunnel. The webhook token is
created on first start. To view, copy, change or regenerate it, open **⚙ Webhooks** in the UI.

## Notes

- Change the ports with environment variables: `$env:Smtp__Port=1025; $env:Urls="http://127.0.0.1:8025"`.
- From WSL2, Windows' loopback is usually reachable at `localhost` when "mirrored" networking is on.
  Otherwise, run the server inside WSL with the Ubuntu guide.
