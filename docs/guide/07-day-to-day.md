# 7. Day to day

[Guide](README.md) · [1. The pieces](01-the-pieces.md) · [2. A backup run](02-a-backup-run.md) · [3. What a backup is made of](03-what-a-backup-is-made-of.md) · [4. Destinations](04-destinations.md) · [5. History](05-history-and-deletion.md) · [6. Getting files back](06-getting-files-back.md) · **7. Day to day**

## Setting up

There is no packaged installer yet. `fallbackplan-agent install` prints the service definition for your platform, which you then apply:

| Platform | The service runs as |
|----------|---------------------|
| Linux | a systemd unit, as root |
| macOS | a launchd daemon, as root |
| Windows | a Windows service, as its own virtual account, `NT SERVICE\FallbackPlan` |

`fallbackplan-agent install --snapshot-helper` prints a second, optional service, the **snapshot helper**, which runs as root or LocalSystem and takes volume snapshots for the service; it is for reading a folder through a volume snapshot, so a file that changes during a backup is captured as one moment. A set asks it only where you tick **capture through a volume snapshot** among the set's other settings in the console, which writes `"capture_through_volume_snapshot": true` in its entry in the configuration file; beside the tick, before you save, the console says of each folder what its disk offers and whether backups will read it through a volume snapshot or as it is, and why, as "this root is on ext4 with no volume manager; captures will be live" on an ordinary Linux disk. The command line cannot change it, but `fallbackplan status` prints `capture:volume-snapshot` on the line of a set that asks. Where no volume snapshot can be taken, because the helper is not running or the folder's volume offers none, the backup reads the folder as it is, completes, and says why in its job's detail; the set's card in the console and its line of `fallbackplan status` say why too, until a backup gives no reason. A backup run by the command line with no service running never asks the helper, and says so.

**First-run setup** happens once, on the computer itself: in the console's three steps (what FallbackPlan is, your passphrase, your owner account), or with `fallbackplan-agent setup`. You choose the [passphrase](01-the-pieces.md#your-passphrase) and acknowledge that losing it loses the backups, then the owner password.

**The console:** run `fallbackplan-web`. It listens only on this computer (127.0.0.1), on a port the system picks unless you give `--port`, and prints the address to open, with a one-time token. Sign in with your owner password.

**The state directory** is `/var/lib/fallbackplan/state` on Linux, `/Library/Application Support/FallbackPlan/state` on macOS, and `%ProgramData%\FallbackPlan\state` on Windows.

## Schedules

| Written as | Means |
|------------|-------|
| `every 30m`, `every 6h`, `every 1d` | That long after the last run finished |
| `daily at 02:00` | At that time each day, in local time |
| (empty) | Only when you ask. This is the default. |

The service checks every minute for work that is due. A set's **full walk** interval is written the same way, and defaults to once a week. When it falls due, a set with a schedule starts a backup that looks in every folder, unless one has started since; it waits for the background window as a scheduled backup does. A set backed up only when you ask looks in every folder at its next backup.

## Which work goes first

- **Anything you start goes first.** Then higher **priority** before lower, then first come, first served. A priority can be set on a set, on a destination, or on a set's use of one destination; the default is 0.
- **Up to two sets back up at once** (`max_concurrent_backups`, from 1 to 5). A change takes effect after the service restarts.
- **A more important backup can pause a less important one.** When every slot is busy and a backup that strictly outranks a running one arrives, the lowest-ranked backup pauses at the end of the file it is on (**Paused**) and resumes later without starting over. If it stays paused for more than an hour, it is cancelled and runs again from the start, safely. Transfers never pause.

## Keeping backups out of your way

| Setting | What it does |
|---------|--------------|
| **Background window** (`background_window`, e.g. `22:00-06:00`) | The hours in which scheduled work may start. It may cross midnight, and applies to the whole installation. Outside it, scheduled backups, syncs, sweeps and drills wait. When the window closes, a running backup parks at the end of the file it is on; after an hour parked it is cancelled and runs again later. Transfers already running finish. |
| **Transfer limit** (`transfer_limit`, per destination) | A byte rate for background work to and from that destination, shared by all its jobs. |
| **Background read limit** (`background_read_limit`) | A byte rate for reading your files during background backups. |
| **Background CPU limit** (`background_cpu_limit`) | The share of all the computer's processors, 1 to 99 %, that background work may use. |

None of these ever holds back something you started. Byte rates are written in binary units, such as `20 MiB/s`; anything under 1 KiB/s is refused. Changes apply without a restart. Set them in the console's **Service settings**, with `fallbackplan settings`, or, for a destination's transfer limit, with `fallbackplan destination-settings`.

## Reading status

Each set shows one glance word. Open its card for the state beneath it, and why.

![The console's glance words and the states under them: never backed up; needs attention for captured and degraded; healthy for protected and verified; unrecoverable](figures/status.svg)

- **Captured** reads *Needs attention*, never *Healthy*: a copy on the drive your files are on dies with that drive.
- **Degraded** and **unrecoverable** are never shown as one "problem" light. The first means act soon; the second means data is already gone.

Each destination of a set has its own row:

| Row | Means |
|-----|-------|
| **in-sync** | Holds everything the newest backup needs |
| **behind** | The set has moved on since this destination's last success, with the reason, such as **syncing** right after a backup |
| **awaiting seed** | Not yet given its first full copy, and being filled from the set's other destinations |
| **unavailable** | Could not be reached. It closes by itself when the destination returns. |
| **failed** | Reached, and the attempt failed anyway |
| **not-supported** | A kind the configuration accepts but this version does not serve yet |

**Jobs** move through **Pending**, **Scanning**, **Reading**, **Segmenting**, **Packing**, **Uploading**, **Publishing** and **Verifying**, and end as **Complete** or **Partial** (complete, with files it could not capture, each named). Other endings:

| Job state | Means |
|-----------|-------|
| **Skipped** | A scheduled run that found no destination it could reach. It read nothing and is not a failure. |
| **Paused** | Stepped aside for a more important backup, or for the background window; still alive. |
| **Retrying** | Trying again after a passing error. |
| **Failed** | It did not finish. A recoverable failure is tried again at the next pass. |
| **Cancelled** | Stopped before it finished. |

**The progress bar** is three equal parts: files scanned, files processed, and files backed up, meaning confirmed by the destinations. It holds at 99 % until the snapshot is published. Each destination's circle shows how many of the newest backup's files it holds, and the set's circle is its least complete destination's. How far behind a destination is, is how many of those files are **not backed up** there: its line in the console says so, and `fallbackplan status` prints it under each destination, such as `3 of 1,204 files not backed up` or `all 1,204 files backed up`.

**Notices** stay until you acknowledge them, across restarts. A warning is shown beside the state of the set it concerns.

## Email

FallbackPlan can email you when a destination has been away longer than its [offline warning](04-destinations.md#while-a-destination-is-away) time. Email is set only in the configuration file:

```json
"email": {
  "server": "smtp.example.org",
  "port": 587,
  "security": "starttls",
  "from": "backups@example.org",
  "to": ["you@example.org"],
  "user": "backups@example.org",
  "password_env": "FALLBACKPLAN_SMTP_PASSWORD"
}
```

- `security` is `starttls`, on port 587 by default, or `tls`, on 465. Mail is never sent unencrypted.
- The password is read from the environment variable `password_env` names; it is never written in the file.
- Each warning is mailed once, with every warning then owed in one message. A send that fails is noted beside the warning and tried again at every pass until it goes, the warning clears, or email is removed.

## When you need help

`fallbackplan diagnostics-export`, or the console's **Diagnostics** view, writes a **diagnostic bundle**: a zip of the recent log, versions, configuration, status, notices and the last 50 jobs, to send to whoever is helping you. It never contains a key, a password or a credential, and contains file paths only if you say so.

## The configuration file

The service's settings live in `config.json` in the state directory. The service reads it again at every pass, so an edit takes effect without a restart, except where noted above. A file from an older version is upgraded as it is read; one with a field the service does not know, or from a newer version, is refused rather than half-understood.

No secret is kept in it. Object-store credentials are kept apart, where only the service can read them, and the email password comes from the environment. `fallbackplan config-export` prints the file, which still says where your backups are; treat it as private.

[Back to the guide](README.md)
