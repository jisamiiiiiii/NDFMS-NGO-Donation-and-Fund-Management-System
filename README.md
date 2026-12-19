# NDFMS — NGO Donation and Fund Management System

**NDFMS** is a multi-tenant, offline-first **WPF (.NET 10)** desktop application built to manage the complete financial lifecycle of Non-Government Organizations (NGOs)—from receiving donations and allocating funds to expense requests, sequential dual approvals, cash disbursements, post-disbursement liquidations, financial reconciliation, and disaster recovery.

---

## Core Architecture & Security Features

- **Multi-Tenant `OrgID` Isolation:** Multiple NGOs share the same platform while global Entity Framework Core query filters and backend guards lock every query to the signed-in user's `OrgID`.
- **5-Role RBAC & Separation of Duties:** Enforced at both the UI navigation and backend service layers so no single user can manage accounts, handle cash, and approve spending simultaneously.
- **Account Security:** Passwords hashed with **PBKDF2-SHA256 (100,000 iterations + random 16-byte salt)**, automatic lockout after **5 consecutive failed login attempts**, **15-minute idle session timeout** (with 60-second warning), and expiring **15-minute password recovery tokens (`REC-...`)**.
- **Financial & Audit Immutability:** Financial records and audit logs use `DeleteBehavior.Restrict` and cannot be edited or deleted. Corrections use auditable **Void** or **Void & Re-record** / **Reversal** workflows with live balance protection. Audit logs include a **SHA-256 chain integrity verifier**.
- **Document Authenticity (`Verify Seal`):** Every Cash Donation Receipt and Disbursement Voucher carries a tamper-evident **`NDFMS-XXXXXXXX`** SHA-256 seal derived from its `GlobalID`, verifiable anytime from the top header bar.
- **Offline-First Hybrid Database & Sync:** Transactions save immediately to local **SQLite** (`%LocalAppData%\NDFMS\ndfms_local.db`) and synchronize idempotently to **Cloud SQL Server (MonsterASP.NET)** with conflict resolution protecting terminal states (`Voided`, `Reversed`, `Disbursed`, `Verified`) and a **13-table Deep Cloud Parity** verifier.
- **Backup & Disaster Recovery:** Portable SQLite backups with **SHA-256 checksums** logged in `BackupHistory` (retaining the latest 7 managed backups), `PRAGMA integrity_check` + `foreign_key_check` verification, **Isolated Sandbox Test Restore**, restore inventory preview, and automatic pre-sync / pre-restore safety snapshots (`auto_before_*.db`).

---

## User Roles & Demo Credentials

All seeded demo accounts use the default password: **`Password123!`**

| Level | Role | Seeded Username (Hope Foundation / Platform) | Primary Responsibilities |
|---|---|---|---|
| 1 | **Super Admin** | `superadmin` | Onboard/suspend/archive NGOs, manage NGO Administrators, platform-wide Audit Logs, Sync, Deep Parity, Backup & Full Restore |
| 2 | **Administrator** | `admin` | Manage org staff, activate sign-ups, unlock accounts, assign coordinators, set Dual-Approval Threshold & org settings, Expense Categories, local Sync/Backup |
| 3 | **Finance Officer** | `finance` | Manage donors & programs, record Restricted/General donations, allocate funds, release partial/full disbursements, verify liquidations, Transaction Ledger, Reconciliation & PDF Board Pack |
| 3 | **Approving Officer** | `approver`, `approver2` | Review pending Step 1 & Step 2 expense requests, approve/return/reject with remarks, monitor program balances & reports |
| 4 | **Program Coordinator** | `coordinator`, `coordinator2` | View assigned programs, submit/draft/revise expense requests, submit post-disbursement expense liquidations |

---

## Tech Stack

- **Platform:** `.NET 10` (`net10.0-windows`) — WPF Desktop
- **ORM:** Entity Framework Core `10.0`
- **Local Database:** SQLite (`Microsoft.EntityFrameworkCore.Sqlite`)
- **Cloud Database:** SQL Server (`Microsoft.EntityFrameworkCore.SqlServer`)
- **PDF Generation:** Custom built-in exporter (`Services/PdfExporter.cs`)

---

## Getting Started

1. **Clone the repository:**
   ```bash
   git clone https://github.com/jisamiiiiiii/NDFMS-NGO-Donation-and-Fund-Management-System.git
   cd NDFMS-NGO-Donation-and-Fund-Management-System
   ```
2. **Configure cloud connection string (optional for offline-only testing):**
   Copy `appsettings.example.json` to `appsettings.json` and update `CloudConnection` with your SQL Server credentials.
   > `appsettings.json` is excluded via `.gitignore` to protect database credentials.
3. **Build and run:**
   ```bash
   dotnet build
   dotnet run
   ```

---

## Defense Script

A full 14-minute Bisaya-English system defense walkthrough covering one complete end-to-end transaction across all five roles is available in [DEFENSE_SCRIPT.md](DEFENSE_SCRIPT.md).
