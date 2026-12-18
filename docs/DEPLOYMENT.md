# Run, host and turn on Google sign-in

Commands are for PowerShell, run in the `flitzerAPI` folder.

## A. Try it on your own computer with Docker

1. Start Docker Desktop and wait until it says it is running.
2. Copy the settings file: `Copy-Item .env.example .env`
3. Make a signing key, as one line, copied to the clipboard (needs Node.js):

   ```powershell
   node -e "process.stdout.write(require('crypto').generateKeyPairSync('ec',{namedCurve:'P-256'}).privateKey.export({type:'pkcs8',format:'pem'}).trim().replace(/\n/g,'\\n'))" | Set-Clipboard
   ```

4. In `.env`, paste it after `JWT_PRIVATE_KEY=` and set `POSTGRES_PASSWORD` to a long password of letters and digits.
5. Start: `docker compose up --build`
6. Open http://localhost:8080/health. In Flitzer, use `http://localhost:8080` as the server address.

`docker compose down` stops it and keeps the data. `docker compose down -v` deletes the data.

## B. Host it free: Render (server) and Neon (database)

Limits below were read from third-party summaries and Neon's FAQ in December 2026. Check [Render pricing](https://render.com/pricing) and [Neon's limits](https://neon.com/faqs/free-plan-limits-and-quotas) before relying on them.

- A free Render service sleeps after 15 idle minutes; the next request takes about a minute.
- Do not use Render's free database: it expires after 30 days. Neon's free plan does not expire that way (1 GB, 100 compute-hours a month).
- Do not add an "uptime pinger". It would use up Neon's monthly compute hours.
- Free hosting suits trying Flitzer with your team, not production.

### 1. Database

1. Sign up at https://neon.com and create a project in a region near you.
2. Press **Connect**, choose the **.NET** format and copy the connection string. It looks like `Host=ep-...neon.tech;Database=neondb;Username=...;Password=...;SSL Mode=Require`.

### 2. Server

1. Sign up at https://render.com with your GitHub account.
2. **New → Web Service**, choose the `flitzerAPI` repository, branch `main`. Render finds the `Dockerfile` (language **Docker**).
3. Instance type **Free**, same region as the database.
4. Add these environment variables:

   | Name | Value |
   |---|---|
   | `ConnectionStrings__Flitzer` | the Neon connection string |
   | `Jwt__PrivateKeyPem` | a new signing key from the command below |
   | `Database__MigrateOnStartup` | `true` |
   | `ReverseProxy__Hops` | `1` |
   | `Google__ClientId` | from part C |
   | `Google__ClientSecret` | from part C |

   This copies a new signing key, as one line, to your clipboard; paste it into the value box. Make it on your own computer, never with a website or chat, and not with Render's **Generate** button.

   ```powershell
   node -e "process.stdout.write(require('crypto').generateKeyPairSync('ec',{namedCurve:'P-256'}).privateKey.export({type:'pkcs8',format:'der'}).toString('base64'))" | Set-Clipboard
   ```

5. Set **Health Check Path** to `/health` and deploy.
6. When it is live, open `https://YOUR-NAME.onrender.com/health`. It should say `Healthy`.
7. In Flitzer, use `https://YOUR-NAME.onrender.com` as the server address.

`Database__MigrateOnStartup` creates and updates the tables when the server starts. Back up before deploying a version that changes the database.

`ReverseProxy__Hops` is how many proxies stand in front, so that sign-in limits count each caller separately. I have not verified it on Render. Do not raise it without checking: a higher number than the truth lets callers fake their address. Only use it where the server cannot be reached except through the host's proxy.

### What free hosting does not give you

- **Cloud monitoring** needs the separate worker (`apps/runner` in the desktop repository), which this guide does not deploy.
- **Email** (invitations and monitor alerts): Render's free services block the SMTP ports, so use Brevo's HTTPS API:
  1. Create a free account at [brevo.com](https://www.brevo.com).
  2. Under **Senders, domains & dedicated IPs**, add your sender address and confirm the code Brevo emails to it. A domain of your own gets better delivery than a free mail address.
  3. Under **SMTP & API → API keys**, create a key. Put it only in Render.
  4. In Render, set `Email__BrevoApiKey` to the key and `Email__From` to the verified sender, then save and redeploy.
  5. If Brevo refuses the server with status 401 in the log, turn off blocking of unknown IP addresses under **Security → Authorised IPs**: Render's addresses change.
- **Always on:** use a paid instance, or a virtual machine running `compose.yml` behind an HTTPS proxy.

## C. Sign in with Google

1. Open https://console.cloud.google.com, and create a project named `Flitzer`.
2. Open **Google Auth Platform** and press **Get started**.
   - App name `Flitzer`, and your email as support address.
   - Audience **External**. Add your contact email and agree to the policy.
3. **Data Access → Add or remove scopes:** tick `openid`, `.../auth/userinfo.email` and `.../auth/userinfo.profile`. Add nothing else: with only these, Google does not require review.
4. **Audience → Publish app**, so that anyone with a Google account can sign in.
5. **Clients → Create client:** type **Desktop app**, name `Flitzer desktop`.
6. Copy the **Client ID** and **Client secret** at once (or download the JSON): the secret may not be shown again.
7. Give them to the server:
   - On Render: the two `Google__` variables above.
   - With Docker: `GOOGLE_CLIENT_ID` and `GOOGLE_CLIENT_SECRET` in `.env`, then `docker compose up -d`.
   - With `dotnet run`: `dotnet user-secrets set "Google:ClientId" "..." --project src/Flitzer.Api`, and the same for `Google:ClientSecret`.
8. Check: `.../api/v1/auth/providers` should show your client ID.
9. In Flitzer: **Team** view, enter the server address, **Sign in with Google**. Your browser opens; choose the account.

If you already have a password account with the same email address, sign in with the password first, then **Settings → Account → Connect Google**.

Never commit the secret, the signing key or the connection string.
