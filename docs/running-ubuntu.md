# Running on Ubuntu (22.04 / 24.04)

## 1. Install the .NET 10 SDK

```bash
sudo add-apt-repository ppa:dotnet/backports   # 24.04 can skip this if dotnet-sdk-10.0 is already in apt
sudo apt-get update
sudo apt-get install -y dotnet-sdk-10.0
dotnet --version
```

If the package isn't available, use Microsoft's script instead:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
bash dotnet-install.sh --channel 10.0
echo 'export DOTNET_ROOT=$HOME/.dotnet; export PATH=$PATH:$HOME/.dotnet' >> ~/.bashrc && source ~/.bashrc
```

## 2. Run it

```bash
cd ~/util-project/temp-mail-server
dotnet run --project src/TempMail.Web
```

Open http://127.0.0.1:9000. SMTP listens on `127.0.0.1:2525`.

## 3. (Optional) Publish and run as a user service

```bash
dotnet publish src/TempMail.Web -c Release -o ~/.local/share/temp-mail-server
mkdir -p ~/.config/systemd/user
cat > ~/.config/systemd/user/temp-mail-server.service <<'UNIT'
[Unit]
Description=Temp Mail Server (local dev email catcher)

[Service]
WorkingDirectory=%h/.local/share/temp-mail-server
ExecStart=%h/.local/share/temp-mail-server/TempMail.Web
Restart=on-failure

[Install]
WantedBy=default.target
UNIT
systemctl --user daemon-reload
systemctl --user enable --now temp-mail-server
journalctl --user -u temp-mail-server -f
```

The database is created at `~/.local/share/temp-mail-server/data/tempmail.db`. Make it private to your user:
`chmod 700 ~/.local/share/temp-mail-server/data`.

## 4. Test it

```bash
# with swaks (sudo apt install swaks)
swaks --server 127.0.0.1:2525 --from me@myapp.dev --to demo@tempmail.local --header "Subject: hi" --body "hello"

# or with Python
python3 - <<'PY'
import smtplib; from email.message import EmailMessage
m = EmailMessage(); m["From"]="me@myapp.dev"; m["To"]="demo@tempmail.local"; m["Cc"]="boss@tempmail.local"
m["Subject"]="Hello"; m.set_content("It works")
smtplib.SMTP("127.0.0.1", 2525).send_message(m)
PY
```

## Receiving real email (optional)

To receive email from Gmail, Outlook or SendGrid, follow [receiving-real-email.md](receiving-real-email.md).
It uses your own domain → Cloudflare Email Routing or SendGrid Inbound Parse → an HTTPS tunnel. The webhook token is
created on first start. To view, copy, change or regenerate it, open **⚙ Webhooks** in the UI.

## Notes

- Ports below 1024 need root. Keep 2525, or set `Smtp__Port=1025`.
- Docker containers can't reach `127.0.0.1` on the host. If you really need that, set
  `Smtp__Host=0.0.0.0`, but only on a trusted machine with the port firewalled (`sudo ufw deny 2525`
  from outside). SMTP has no authentication and isn't protected by the webhook token. To get mail from the internet,
  use the tunnel setup in [receiving-real-email.md](receiving-real-email.md) instead.
- To wipe everything, stop the server and delete `data/tempmail.db*`, or click **Delete all mail**.
