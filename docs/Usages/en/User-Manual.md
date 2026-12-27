# ImagingFlow Gateway V1.0 User Manual (For Non-IT Staff)

| Item | Details |
|---|---|
| Software version | ImagingFlow Gateway `1.0.0` |
| Intended readers | Reception and radiography staff, department administrators, authorized research-export staff, auditors and managers — no programming or server knowledge required |
| What you need from IT | Access address, your personal username and initial password, your role, how to join the hospital network/VPN, and the support contact |
| Companion documents | *Function Manual*, *Installation and Deployment Guide* (same language folder) |

> **Remember three simple rules**
> 1. **Green** on the screen means normal, **yellow** means plan ahead, and **red** means call IT immediately. **Never delete files yourself** on yellow or red.
> 2. Images are protected by “store safely first, then forward”. **Never rename, move or delete image files on the server yourself.**
> 3. **Never share passwords, API tokens or private keys**, and never write them on notes or post them in chat groups. If you see a certificate warning or do not understand an error, stop and contact IT.

---

## 1. Before You Start: Your Access Card

Confirm the following with IT and keep your own quick reference card (never write your password on it):

| Item | My details (example) |
|---|---|
| Access address | `http://<hospital-server>:5080/login` (or the `https://...` address from IT) |
| My username / role | e.g. `zhangsan` / Read-only or Operator |
| Network | Hospital LAN, or connect to the hospital VPN first |
| Recommended browser | A recent version of Edge, Chrome or Firefox |
| IT support phone/ticket | ____________________ |

**First-time steps:**

1. Connect to the hospital network (or VPN) and open the address provided by IT.
2. Enter your username and password on the sign-in page.
3. If you see “account locked” or “wrong password”:
   - Five wrong attempts in a row lock the account for 15 minutes. Wait, then try again, or ask an administrator to reset your password.
   - Do not guess repeatedly and never borrow someone else’s account.
4. After signing in, check that **Dashboard** shows normal status. If you see a warning, follow the checks in section 3.
5. Click **Log out** at the top right when finished, especially on a shared computer.

> **About roles:** Read-only users can view. Operators can retry jobs, run node tests and restore archives. Administrators manage users, routes and settings. Auditors mainly review logs. Request any additional access through the proper approval process rather than asking for someone else’s login.

---

## 2. Getting Around: What Each Menu Is For

![Admin console page map](../assets/console-map.svg)

*Figure 1: The left-hand menu after sign-in. You may see fewer menus depending on your role — that is normal access control.*

| What you want to do | Where to click | What you can do (plain language) |
|---|---|---|
| See whether everything is OK | **Dashboard** | Overview of nodes, routes, transfers, objects and storage |
| Check “is the destination PACS online?” | **Nodes** | View destination nodes and click **C-ECHO**, like “phoning the other side to ask if it is there”. Adding/editing nodes is normally done by an administrator or operator |
| See where images are sent | **Routes** | Check whether rules are enabled. Change carefully — one field at a time, with IT review |
| See whether images were delivered | **Transfers** | Inspect job statuses; retry, pause, resume or cancel eligible jobs (depending on role) |
| Find a particular exam | **Objects** | View received objects, checksums and routing/archive status. View only — do not move files |
| See whether disk space is enough | **Storage** | Green/yellow/red light, free space and protection reasons. You can run a **dry-run**, which deletes nothing |
| Retrieve images from remote archive | **Archive & Restore** | View archive jobs and Verified copies; restore by Study/Series ID (operator/admin permission required) |
| Prepare research data | **Research Export** | Filter → preview → create export → download manifest and report. Authorized roles only; output is de-identified data |
| Check “who did what and when” | **Audit logs** | Filter by time/actor/action for traceability. Never edit or bypass audit records |
| Manage accounts and tokens | **Settings** | Administrators create/enable/disable users, reset passwords, adjust roles and issue/revoke API tokens |

---

## 3. Runtime Environment Check — A 60-Second Daily Check

You do not need to understand servers to judge whether the system is healthy today. Follow these checks in order.

### 3.1 One-Minute Checklist (Ordinary Users)

| Step | Check | Where | Normal looks like | If not normal |
|---|---|---|---|---|
| 1 | Can you open the page? | Browser address | Sign-in page appears and login works | Check network/VPN, then section 6 |
| 2 | Any overall warning? | Dashboard | No red error banner; service state normal | Take a screenshot and call IT |
| 3 | What colour is the storage light? | Storage page | **Green Normal**, more than 20% free | Yellow: contact IT today to plan; Red: call IT immediately and stop sending |
| 4 | Any stuck images? | Transfers | No large numbers of `Failed` / `Dead Letter`; no long-running `RetryWait` | Use C-ECHO on the node, then report to IT (sections 5, 6) |
| 5 | Any alerts? | Dashboard/alerts | No new alerts, or alerts already handled | Record alert time and text; send to IT |
| 6 | Is there a security padlock (if HTTPS is used)? | Browser address bar | Padlock/secure connection, no warning | **Never click “continue anyway”**. Stop and call IT |
| 7 | Is your computer time correct? | System clock | Date, time and time zone right | Enable automatic time sync or contact IT |

> **For IT colleagues only (ordinary users can skip):**
> ```bash
> curl -sS http://<server-LAN-IP>:5080/health/live     # process alive: expect 200
> curl -sS http://<server-LAN-IP>:5080/health/ready    # expect status=ready; database/spool/dicom_listener all healthy
> ```
> If `live` fails, the service is not running or there is a network problem. If `ready` reports `degraded`, the database, Spool disk or DICOM listener needs attention — check the specific component. Do not restart servers “to see if it helps”.

### 3.2 Understanding System and Storage States

- **`ready`** — service process, database, Spool and DICOM listener are all working; images can be received normally.
- **`degraded`** — the service is up but a component has a problem (database disconnected, Spool unwritable, DICOM listener not started, Worker not running). Images may not be received or delivered — contact IT.
- **`Normal` storage (green)** — reception allowed; continue routine monitoring.
- **`Warning` storage (yellow)** — less than 20% free; reception still allowed, but archive/cleanup/expansion must be scheduled today. Do not wait for red.
- **`Critical` storage (red)** — less than 10% free; reception stops and devices receive a failure. Call IT immediately, free/expand space first, and wait for the state to return to Normal before sending again.
- **`Recovery`** — space has been freed but the system needs to satisfy buffer/hysteresis conditions before accepting again. Wait for recovery; do not resend large batches.
- **`Offline`** — the disk/volume probe failed and reception is paused. Contact IT to check the disk or mount immediately.

---

## 4. Storage Configuration and Management (No Disk Expertise Needed)

![Storage protection traffic light](../assets/storage-protection.svg)

*Figure 2: Disk space works like a water tank level: green normal (>20%), yellow warning (10–20%), red critical (<10%). In the red zone, never keep sending large batches and never delete files yourself.*

### 4.1 Think of Four Spaces

| Name | Everyday analogy | What it holds | Who handles it |
|---|---|---|---|
| **Spool** | Front-desk tray | Newly received files waiting for delivery to PACS or archive | IT manages capacity; **everyone: never delete/move files** |
| **PostgreSQL** | Library index cards | Where each image is, job status, routing, audit records | IT backs up and maintains |
| **Backup folder** | Safe copies | Database and config snapshot for recovery from mistakes or failed upgrades | IT backs up regularly and copies off-host |
| **Remote archive (optional)** | Off-site warehouse | Verified image copies that allow local space to be freed and images to be restored later | IT configures mount/window; operators restore |

### 4.2 What You Can and Cannot Do on the Storage Page

- **You can see:** current state (green/yellow/red), free percentage and bytes, why reception was rejected, retention policy and cleanup candidates.
- **You can do (with permission):** run a **dry-run** during testing or with IT guidance to see which objects would be affected. **Dry-run only looks; it never deletes.**
- **You must not:** delete files in `spool/` on the server, edit the database, or disable protection / force cleanup just to turn a red light green. That breaks the link between files and index and makes recovery much harder.
- **Default policy:** **automatic cleanup is OFF by default** — a deliberate safety choice. Only after IT confirms archive, backup and restore are reliable should cleanup be evaluated.

### 4.3 What to Do on Yellow or Red

| What you see | Meaning | Do these three things now | Do not |
|---|---|---|---|
| **Yellow Warning** | Less than 20% free | ①Screenshot; ②tell IT to schedule expansion/archive; ③confirm it is handled today | Don’t postpone; don’t delete files yourself |
| **Red Critical** | Less than 10% free, reception stopped | ①Phone IT immediately; ②tell technologists not to resend repeatedly; ③record the time | Don’t resend batches; don’t delete Spool files |
| **Offline** | Storage volume unavailable | ①Call IT to check mount/disk; ②pause sending | Don’t format disks; don’t reboot and walk away |
| **Recovery** | Space freed, system self-checking | Wait for IT to confirm green; verify with one small test object | Don’t send a large backlog all at once |

> **Safety bottom line:** cleanup requires a **Verified** remote copy first. Without a verified copy the system keeps the local file rather than losing an image to free space.

---

## 5. Certificate Security Configuration (Browser Padlock Common Sense)

![Certificate and TLS protection](../assets/tls-certificates.svg)

*Figure 3: Two certificate-protected channels: ① people/browsers ↔ management page; ② imaging devices ↔ gateway ↔ PACS. The padlock means identity and transfer are protected.*

### 5.1 What Is a Certificate and Why Should Non-IT Staff Care?

A certificate is the server’s “electronic ID card”. Your browser uses it to verify that you reached the **real hospital gateway**, not an impostor, and encryption protects your password and actions. DICOM TLS adds a similar encrypted, identity-checked channel between devices and the gateway.

**You only need to recognise and use it — you never generate certificates:**

1. Open the **`https://`** address from IT; the address bar should show a **padlock** with no red warning.
2. On first use, confirm certificate details as guided by IT (for example the address/organisation are correct). If IT asks you to install the hospital root certificate, obtain it only from official IT channels.
3. **Never** click “Advanced → Proceed anyway” when you see “connection is not private / certificate invalid / expired”. Stop, take a screenshot (including the error text) and call IT.
4. IT will notify you before certificate renewal and replace it during a maintenance window. **Private keys and certificate passwords are not ordinary-user tasks** — do not ask for them, copy them or send them via chat.
5. A badly wrong computer/phone clock causes false certificate errors; enable automatic time sync.

### 5.2 How to Help Around Certificate Renewal

| When | What to do |
|---|---|
| You receive an expiry notice (ideally 30 days ahead) | Check the service address and expiry date; ask IT about the maintenance plan |
| Before maintenance | Save your work and log out; avoid sending large batches during the window |
| After maintenance | Reopen the `https://` address, confirm the padlock, sign in, and run one C-ECHO/small test send |
| If something looks wrong | Tell IT the exact time, error text and screenshot; **never** change browser security settings or hosts to “bypass” it |

### 5.3 DICOM TLS (If Your Devices Use Encrypted DICOM)

- If a device or PACS reports “TLS/certificate/connection refused”, first confirm whether IT changed the device network or AE Title; record the exact message and let IT check certificates and time on both ends.
- If IT announces a certificate rotation for a device, pause that device’s sending for a few minutes as instructed, then test with one synthetic object afterwards.

---

## 6. Common Troubleshooting (What to Do First, Whom to Call)

![Non-IT troubleshooting decision tree](../assets/troubleshooting-tree.svg)

*Figure 4: Four troubleshooting branches: page/sign-in, image send/receive, storage/certificate warnings, and archive/export/backup. Do the safe checks first; when unsure, stop and call IT.*

### 6.1 Quick Reference Table

| What I see | Likely reason (plain language) | What I can check first | When to call IT / what to include |
|---|---|---|---|
| Page will not open / spins forever | Not on hospital LAN/VPN; wrong address; service down or blocked by firewall | Check VPN and URL; try another browser; ask a colleague if they can open it | Call IT immediately; include time, computer IP if known, screenshot |
| Sign-in says wrong username/password | Typo; account locked; admin disabled account | Check caps/input method; wait 15 minutes and try once; don’t keep guessing | Ask administrator to reset/enable; **never send your password to anyone** |
| Page opens but says “unauthorised/forbidden” | Your role lacks permission for that action | Review your role; request change through approval | Provide the action attempted and exact message; don’t borrow admin accounts |
| Device fails to send images | Wrong destination IP/port/AE Title; firewall; storage red; DICOM TLS mismatch | Note the device error; tell technologists not to resend repeatedly | Give IT the device error text, time and device AE Title; never send real patient data to chat groups |
| Page shows received, but PACS has no image | Destination PACS offline/maintenance; route mismatch; transfer retrying/failed; destination certificate issue | Check Transfers for `Failed`/`DeadLetter`/`RetryWait`; ask an operator to C-ECHO the node | Give IT/operator Study/object ID (not full patient records), task status and time |
| Storage shows yellow/red | Low disk space (<20%/<10%) or mount problem | Screenshot; notify IT; stop sending on red; **delete nothing** | Yellow: call IT today; Red: phone immediately with screenshot and time |
| Browser shows red certificate warning | Expired certificate, address mismatch, wrong clock or untrusted certificate | **Stop; do not continue**; check computer clock | Call IT immediately; send screenshot, address and error code |
| Archive job failed / restore unavailable | Remote storage full/disconnected/permission error; or no Verified copy | Check Archive page error; note Study/Series ID | Contact operator/IT; don’t delete local files or copy files into Spool manually |
| Research export blocked | Burned-in pixel text risk; de-identification validation failed; low space; no permission | Read the page message; ask authorized staff to review; do not bypass | Contact administrator/research lead with export job ID and blocking reason |
| Backup/restore error | `409` means target is not empty (protects existing data); wrong path/ID; disk/DB issue | Confirm with IT that an empty target environment is intended; don’t force repeatedly | IT handles; include backup ID/time and full error text |
| System slow/timeouts | Disk nearly full; busy database/network; many retries; concurrent exports | Check storage light and transfer backlog; pause bulk exports temporarily | Note time, duration and slow pages; tell IT |

### 6.2 Support Request Template (Copy and Paste)

```text
[Time] __:__ on ____-__-__ (as exact as possible)
[Area] Cannot open page / Cannot sign in / Device send failed / PACS did not receive / Storage alert / Certificate warning / Other
[What I was doing] e.g. sending 1 CT study / opening Storage / signing in / creating research export
[Exact message] Paste the full on-screen text or attach a screenshot (mask direct identifiers such as patient name)
[IDs] Device AE Title: ______; Study/Series/SOP ID: ______; Job/Export/Backup ID: ______
[Already tried] e.g. reconnected VPN, reopened browser, waited 15 minutes, asked operator for C-ECHO (result: __)
```

> **Never send by ordinary email, chat group or ticket in plain text:** passwords, admin API tokens, database connection strings, certificate private keys, license file contents, raw patient images or direct identifiers. If troubleshooting needs data, use IT-approved channels (redacted screenshots, diagnostic bundles).

### 6.3 Stop and Phone Immediately (Do Not Just Send a Message)

- Storage shows **red Critical** or **Offline** while devices keep sending;
- A browser certificate warning appears and you cannot confirm the cause, or someone asks you to “continue anyway”;
- Many `Failed/DeadLetter` jobs appear, or the destination PACS receives nothing;
- Backup/restore reports `missingFiles` or `checksumMismatches` that are not empty, or someone asks you to force restore/delete;
- You suspect an account, token or certificate private key was exposed.

---

## 7. Daily / Weekly / Monthly Cheat Sheet

### 7.1 Every Day (2–3 Minutes)

- [ ] Can sign in; Dashboard has no red alerts
- [ ] Storage light green (yellow handled today; red reported immediately)
- [ ] No large number of failed or Dead Letter transfers
- [ ] Browser padlock normal when using HTTPS
- [ ] Log out before leaving (mandatory on shared computers)

### 7.2 Every Week (5–10 Minutes, Operator/Admin)

- [ ] Spot-check 1–2 routing rules match current department workflow
- [ ] Run C-ECHO to each destination node
- [ ] Check archive jobs run in window and no failed copies
- [ ] Review alerts and audit records for unhandled items
- [ ] Remind IT to check backup success and disk growth trend

### 7.3 Monthly / On Change

- [ ] With IT, confirm at least one restore rehearsal in a test environment
- [ ] Check certificate expiry (renew 30 days ahead; replace/validate 7 days ahead)
- [ ] Admin removes unused accounts and API tokens
- [ ] Research exports delivered and retained per approval policy; expired exports cleaned per rules
- [ ] Notify IT before device, PACS or network changes, with a rollback plan

---

## 8. Frequently Asked Questions

**Q1: The device says success after sending, but PACS has not shown the image yet.**  
A: Device “success” means the gateway has safely stored the image and index; it delivers to PACS in the background and retries if PACS is temporarily offline. Check Transfer status — do not resend the same exam just because PACS is slow.

**Q2: Storage is yellow/red — can I delete old images?**  
A: No. Check the Storage page and call IT. Cleanup happens only when policy and verified archive conditions are met, by authorized operations, so files and index stay consistent.

**Q3: Browser says the certificate is unsafe — can I click “continue”?**  
A: No. It may be expired, an impostor, wrong address or wrong clock. Stop, call IT and let them fix it properly.

**Q4: Why is a research export blocked?**  
A: Pixel-burned text (e.g. names/dates in the image) cannot be guaranteed removed by tag cleaning; de-identification validation may fail or space may be low. Do not bypass — follow the message and contact the administrator or qualified reviewer.

**Q5: Half my jobs failed — must we resend everything?**  
A: Usually not. Ask the operator to retry failed/paused jobs after a successful C-ECHO to the destination. Follow IT guidance only if source files are damaged or the device itself misbehaves.

**Q6: Why can’t the admin assign me the “Research Export” role in Settings?**  
A: `research_exporter` is a dedicated higher-privilege role configured by an administrator/implementation engineer through the API after approval. The standard Settings page lists the four common roles (admin, operator, read-only, auditor).

**Q7: What does “restore target not empty 409” mean?**  
A: It is a safeguard preventing a backup from overwriting a database that already contains data. IT should confirm the target and plan before proceeding; ordinary users should not retry force restore.

**Q8: Can I install some tool on my PC to “help fix” things?**  
A: Do not install unapproved software or change Windows/firewall/trust settings. Use the IT support process.

---

## 9. Safety and Compliance Reminders (Read With IT and Department Leads)

- **Data minimisation:** use data only for approved clinical or research purposes. Use synthetic or de-identified data for testing and training unless explicitly authorised.
- **Accounts and tokens:** one person one account; API tokens are issued by administrators for integrations, shown once at creation, stored safely, and revoked immediately if exposed.
- **De-identification is not a guarantee of 100% non-re-identifiability:** exports use a versioned profile and validator, but pixel burned-in text and rare identifying combinations still need human review and governance.
- **Compliance boundary:** the product provides technical safeguards, audit and de-identification capabilities, but makes no certification-style or absolute compliance promise. Your organisation remains responsible for privacy, research ethics and applicable regulations.
- **Preserve evidence:** record time, exact page text, masked screenshots and IDs. Do not delete logs or change settings “to try something”, so IT can diagnose accurately.

---

## 10. Contacts and Escalation (Fill In and Post in the Department)

| Situation | Primary contact | Phone/ticket | Backup contact |
|---|---|---|---|
| Page/sign-in issues | | | |
| Red storage/disk alert | | | |
| Device send/PACS missing | | | |
| Certificate/security incident | | | |
| Research export approval | | | |

**Escalation:** ordinary user → department operator/admin → IT operations → project delivery lead. For red storage alerts, security incidents or data-integrity concerns, **phone IT directly** rather than waiting or only sending a message.

---

## 11. Figures and Companion Material

- [Function Manual](Function-Manual.md): complete functions, architecture, boundaries and glossary.
- [Installation and Deployment Guide](Installation-and-Deployment-Guide.md): for IT/implementation — installation, storage/capacity, certificates, backup and upgrades.
- Figure assets: `../assets/` (offline-viewable SVG files).
- Other languages: `../zh-CN/使用手册.md`, `../es/Manual-de-Usuario.md`.
