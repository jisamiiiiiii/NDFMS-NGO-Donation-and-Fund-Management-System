# NDFMS – 14-MINUTE SYSTEM DEFENSE SCRIPT (BISAYA-ENGLISH)
**NGO Donation and Fund Management System**

---

### Quick Credential Cheat Sheet (All Passwords: `Password123!`)

| Role | Full Name | Username | Password |
|---|---|---|---|
| **Super Admin** *(seeded)* | Maria Santos | `superadmin` | `Password123!` |
| **Administrator** | Marites Villanueva | `admin.ldf` | `Password123!` |
| **Finance Officer** | Rodelio Fernandez | `finance.ldf` | `Password123!` |
| **Approving Officer 1** | Atty. Danica Flores | `approver1.ldf` | `Password123!` |
| **Approving Officer 2** | Dr. Gabriel Ramos | `approver2.ldf` | `Password123!` |
| **Program Coordinator** | Jomar Castillo | `coord.ldf` | `Password123!` |

*(Tip: Copy `Password123!` to your clipboard before starting so you just press `Ctrl+V` on every login/password box.)*

---

## PART 1 – INTRODUCTION AND SYSTEM OVERVIEW
### `0:00–1:30` | Before Logging In

**SAY:**  
Good day, Sir and members of the panel.  
Today, we will present our **NDFMS**, or **NGO Donation and Fund Management System**.  
As we all know, ang mga Non-Government Organizations or NGOs nag-handle og different financial activities, such as receiving donations, managing program budgets, processing expense requests, approving payments, and generating financial reports.  
However, kung manual records or separate spreadsheets ra ang ginagamit, mahimong lisod i-monitor kung asa padulong ang kwarta. This can result in incorrect fund allocation, overspending, missing receipts, and incomplete financial records.  
Mao ni ang problem nga among gustong ma-address through NDFMS.  
Our system is a **multi-organization, offline-first desktop application** nga nag-manage sa complete financial process sa usa ka NGO—from receiving donations, allocating funds, requesting expenses, approving payments, releasing cash, up to verifying the actual expenses.  
For the database, we use **SQLite** for local storage, and it synchronizes records with our **cloud SQL Server** database hosted through **MonsterASP.NET**.  
Our system has four main objectives:
- **First is Accountability.** We separate financial responsibilities among users para dili usa ra ka person ang mag-control sa entire transaction.
- **Second is Financial Accuracy.** We monitor available, committed, and disbursed funds to prevent overspending.
- **Third is Transparency.** We maintain transaction histories, receipts, vouchers, and audit logs para traceable ang financial activities.
- **And lastly, Data Continuity.** Users can still work offline, and once naa nay internet connection, the system can synchronize the records to the cloud.

Our system is organized into **six core modules**, covering platform governance, donations and fund allocation, expense requests and approvals, disbursements and liquidation, financial reporting, and system security with synchronization and backup.  
For this demonstration, we will use one sample organization, **Lingap Davao Foundation**, and show how one complete financial transaction works using all five user roles.

---

## PART 2 – LIVE SYSTEM DEMONSTRATION

### STEP 1 – SUPER ADMIN: ORGANIZATION REGISTRATION (`1:30–2:20`)

**ACTION:**
- Log in as **`superadmin`** / **`Password123!`**
- Open **`Organizations`** → Click **`+ Add Organization`**
- Enter:
  - Organization Name: **`Lingap Davao Foundation`**
  - Address: **`74 Jacinto St, Davao City`**
  - Contact Number: **`(082) 233-4800`**
  - Check **`Also create initial Administrator account now`**
  - Administrator Full Name: **`Marites Villanueva`**
  - Administrator Username: **`admin.ldf`**
  - Administrator Password: **`Password123!`**
- Click **`Save`** and **`Log Out`**

**SAY:**  
So, first, we have our **Super Admin**.  
Ang Super Admin mao ang responsible sa overall platform management, including registering the NGOs nga mogamit sa system.  
Here, I am creating our sample organization, **Lingap Davao Foundation**, together with its initial Administrator account.  
Once registered, automatically mag-assign ang system og unique Organization ID or `OrgID`.  
Importante ni because even though multiple NGOs can use the same platform, separate gihapon ilang financial records. Meaning, dili makita or ma-access sa usa ka organization ang records sa lain nga organization.  
The system also initializes default records, including an **Anonymous Donor** and **6 default expense categories**.  
Another important thing is that the Super Admin does not directly handle donations or approve expenses—platform management ra iyang responsibility. This helps maintain separation of duties.  
And instead of permanently deleting organizations, the system provides suspension, deactivation, and archival processes para preserved gihapon ang financial history.

---

### STEP 2 – ADMINISTRATOR: STAFF ACCOUNTS AND APPROVAL POLICY (`2:20–3:15`)

**ACTION:**
- Log in as **`admin.ldf`** / **`Password123!`**
- Open **`Users`** → Click **`+ Add User`** × 4 (Password: **`Password123!`** for all):
  - **Finance Officer** – `Rodelio Fernandez` | `finance.ldf`
  - **Approving Officer** – `Atty. Danica Flores` | `approver1.ldf`
  - **Approving Officer** – `Dr. Gabriel Ramos` | `approver2.ldf`
  - **Program Coordinator** – `Jomar Castillo` | `coord.ldf`
- Open **`Approval Threshold`**:
  - Threshold Amount: **`20000.00`**
  - Reason: **`Board policy requiring two approvals for expenses above ₱20,000`**
- Click **`Save Threshold`** and **`Log Out`**

**SAY:**  
Next, we have the **Administrator**.  
Ang Administrator maoy nag-manage sa staff accounts and operational settings sa organization.  
Here, I am creating four accounts: one Finance Officer, two Approving Officers, and one Program Coordinator.  
Each account has its own role and permissions. This is what we call **Role-Based Access Control**.  
Meaning, dili tanan users parehas og access—each user can only access the features necessary for their assigned responsibilities.  
For this organization, I am setting the approval threshold to **₱20,000**.  
So, kung ang expense request molapas og ₱20,000, kinahanglan og approval from **two different Approving Officers** before Finance can release the money. Note also nga dili mo-allow ang system og threshold above ₱0 kung wala'y at least two active Approving Officers.  
The system also supports account activation, lockout recovery after 5 failed attempts, activity monitoring, and temporary recovery tokens. This helps ensure nga controlled ang access, especially since financial information ang atong gi-handle.

---

### STEP 3 – FINANCE OFFICER: DONOR, PROGRAM, DONATIONS & VERIFY SEAL (`3:15–4:45`)

**ACTION:**
- Log in as **`finance.ldf`** / **`Password123!`**
- Open **`Donors`** → **`+ Add Donor`**:
  - Type: **`Organization`** | Name: **`Southern Mindanao Partners Inc.`** | Contact: **`(082) 277-6100`** | Email: **`grants@smpartners.ph`** | Address: **`Bajada, Davao City`** → **`Save`**
- Open **`Programs`** → **`+ Add Program`**:
  - Code: **`CARE-01`** | Name: **`Community Medical Outreach`** | Description: **`Mobile checkups and medicine kits`** → **`Save`**
- Open **`Donations`** → **`+ Record Donation`** *(Restricted)*:
  - Donor: **`Southern Mindanao Partners Inc.`** | Amount: **`30000.00`** | Classification: **`Restricted`** | Program: **`Community Medical Outreach`** | Remarks: **`Q4 Medical Outreach Grant`** → **`Save Donation`**
- **Verify Seal Check:**
  - Double-click **`DN-2026-0001`** → copy **`Authenticity Seal`** (`NDFMS-XXXXXXXX`) → *(optional: click **`Print Receipt PDF`**)* → **`Close`**
  - Click **`Verify Seal`** in the **Top Header Bar** → paste `NDFMS-XXXXXXXX` → click **`Verify Seal`** → show green **`Verified Authentic`** banner → **`Close`**
- Click **`+ Record Donation`** *(General)*:
  - Donor: **`Anonymous Donor`** | Amount: **`20000.00`** | Classification: **`General`** | Remarks: **`Walk-in general cash gift`**
  - Click **`Save & Allocate Now`**
  - In **Allocate Funds**: select **`DN-2026-0002`** | Target: **`Community Medical Outreach`** | click **`50%`** (`10000.00`) → **`Allocate`** → **`Log Out`**

**SAY:**  
Now, let's proceed to our **Finance Officer**.  
Ang Finance Officer maoy responsible sa pag-manage sa financial records sa organization.  
First, I will register our donor, **Southern Mindanao Partners Inc.** Then, mag-create ta og program called **Community Medical Outreach** (`CARE-01`).  
Now, I will record two donations para makita nato ang difference between restricted and general donations.  
For our first donation, we have **₱30,000** from Southern Mindanao Partners Inc.  
This is classified as **Restricted Donation** because ang donor mismo nag-specify kung asa dapat gamiton ang iyang donation—para sa Community Medical Outreach. That's why the system automatically allocates the full **₱30,000** to that specific program.  
I will also show the receipt verification feature. Our official receipts and vouchers have a **SHA-256-based authenticity seal** (`NDFMS-XXXXXXXX`). Through **Verify Seal** here in the top bar, any user can check whether the document's recorded seal is still valid or if it has been voided or altered.  
Next, we have another donation worth **₱20,000** under **Anonymous Donor**, classified as **General Donation**.  
Unlike restricted donations, ang general donations can be allocated depending on the organization's priorities. For this example, I will allocate **₱10,000** to Community Medical Outreach, while the remaining **₱10,000** stays in the unallocated general fund.  
So, at this point, ang total donations received sa organization kay **₱50,000**—out of that amount, **₱40,000** is allocated to our outreach program, while **₱10,000** remains unallocated.  
Another important feature is controlled correction: kung naay incorrect donation record, dili lang siya basta-basta i-delete. Authorized users must follow the **Void** or **Correct Entry** process and provide a reason, which helps preserve the organization's financial history.

---

### STEP 4 – ADMINISTRATOR: PROGRAM COORDINATOR ASSIGNMENT (`4:45–5:10`)

**ACTION:**
- Log in as **`admin.ldf`** / **`Password123!`**
- Open **`Assign Coordinators`** → **`+ Assign Coordinator`**
- Select **`Jomar Castillo`** → check **`CARE-01 — Community Medical Outreach`** → **`Assign Selected`** → **`Log Out`**

**SAY:**  
Before the Program Coordinator can manage the program, kinahanglan sa siya i-assign by the Administrator.  
Here, I am assigning **Jomar Castillo** to **Community Medical Outreach**.  
This ensures nga ang Coordinator can only access and manage the programs assigned to him—so dili basta-basta maka-access ang employees sa funds or records sa programs nga wala sa ilang responsibility.

---

### STEP 5 – PROGRAM COORDINATOR: EXPENSE REQUEST (`5:10–6:00`)

**ACTION:**
- Log in as **`coord.ldf`** / **`Password123!`**
- Open **`My Programs`** → show **`₱40,000.00`** available balance
- Click **`Submit Request`**:
  - Program: **`Community Medical Outreach`**
  - Category: **`Supplies`**
  - Amount: **`25000.00`**
  - Purpose: **`Purchase BP monitors, vitamins, and outreach medicine kits`**
  - Point to amber **`Dual Approval Required`** notice
- Click **`Submit Request`** and **`Log Out`**

**SAY:**  
Next, we have our **Program Coordinator**.  
Since assigned na si Jomar sa **Community Medical Outreach**, mao ra nga program ang iyang makita and ma-manage based on his assigned access.  
As we can see, the program currently has **₱40,000** available balance.  
Now, I will submit an expense request worth **₱25,000** for purchasing BP monitors, vitamins, and medical supplies.  
Since ang amount kay above sa **₱20,000** approval threshold, automatically mo-display ang system og **Dual Approval Required**. Meaning, kinahanglan og two different Approving Officers before ma-approve ang request.  
The system also checks the available program balance before accepting the request. Importante ni para malikayan ang pag-submit og expenses nga mas dako pa sa available funds. Once submitted, the request is forwarded to the Approving Officers for review.

---

### STEP 6 – APPROVING OFFICERS: DUAL APPROVAL (`6:00–7:10`)

**ACTION:**
- Log in as **`approver1.ldf`** / **`Password123!`**
  - Open **`Review Requests`** → select **`ER-2026-0001`** (`₱25,000`) → **`Review & Decide`**
  - Remarks: **`Supplier quotes verified.`** → **`Approve`** → Confirm → **`Log Out`**
- Log in as **`approver2.ldf`** / **`Password123!`**
  - Open **`Review Requests`** → select **`ER-2026-0001`** → **`Review & Decide`**
  - Remarks: **`Final dual approval granted.`** → **`Approve`** → Confirm
  - Open **`Program Balances`** → show:
    - Fund Balance: **`₱40,000.00`** | Committed: **`₱25,000.00`** | Available: **`₱15,000.00`**
  - **`Log Out`**

**SAY:**  
Now, let's proceed to our **Approving Officers**.  
First, Atty. Danica reviews the submitted request and provides remarks before approving it.  
After the first approval, notice nga ang status mahimong **Partially Approved** (`1 of 2`). Meaning, one out of the two required approvals has already been completed.  
Next, we log in using our second Approving Officer account, Dr. Gabriel. The second officer must independently review the same request before providing the final approval.  
Dili pwede nga one person ra ang mo-provide sa duha ka approvals—the system requires two different Approving Officers.  
Once approved by both officers, let's check **Program Balances**: the program has **₱40,000** in total funds, **₱25,000** committed, and **₱15,000** available.  
Take note nga wala pa ni na-release nga money; however, gi-reserve na siya for the approved expense. This prevents the organization from using the same funds for multiple expense requests.  
Also, the Approving Officers only authorize the expenses—dili sila ang mo-release sa money. That responsibility belongs to Finance.

---

### STEP 7 – FINANCE OFFICER: CASH DISBURSEMENT (`7:10–7:55`)

**ACTION:**
- Log in as **`finance.ldf`** / **`Password123!`**
- Open **`Disbursements`** → select **`ER-2026-0001`** → click **`Release Cash`**
- Enter:
  - Amount: **`25000.00`**
  - Method: **`Cash`**
  - Reference: **`OR-1001`**
  - Payee: **`Jomar Castillo`**
  - Voucher: **`CV-2026-0001`**
- Click **`Release Disbursement`**
- Hover over **`CV-2026-0001`** in **Disbursement History** to show generated voucher & **`Authenticity Seal`** *(or click **`Print Voucher PDF`**)* → **`Log Out`**

**SAY:**  
After ma-complete ang required approvals, the request is now ready for disbursement. So, balik ta sa **Finance Officer**.  
Here, Rodelio releases the approved **₱25,000** and records the payment details, including the payment method, reference number, and payee.  
Once released, automatically mag-generate ang system og **Disbursement Voucher** (`CV-2026-0001`) with its own reference number and authenticity seal.  
The system also supports partial disbursements, while ensuring nga dili molapas ang disbursement sa approved and remaining amount, and preventing duplicate releases. Through this, naa tay clear record kung pila ang gi-release, unsaon pag-release, and kinsa ang nakadawat sa money.

---

### STEP 8 – PROGRAM COORDINATOR: EXPENSE LIQUIDATION (`7:55–8:45`)

**ACTION:**
- Log in as **`coord.ldf`** / **`Password123!`**
- Open **`Liquidations`** → select **`ER-2026-0001`** → click **`Submit / Draft Liquidation`**
- Enter:
  - Actual Spent: **`22000.00`** *(confirm auto-computed Unused: **`₱3,000.00`** → `Returned to Fund`)*
  - Breakdown: **`BP monitors: ₱12,000 (OR #4412); Vitamins and kits: ₱10,000 (OR #4418)`**
  - Settlement Notes: **`Returned ₱3,000 unspent cash to Finance.`**
- Click **`Submit Liquidation`** and **`Log Out`**

**SAY:**  
After purchasing the supplies, dili pa kutob ang responsibility sa Program Coordinator.  
Kinahanglan niya i-account kung asa gyud nagasto ang money nga iyang nadawat—this process is called **Expense Liquidation**.  
Here, Jomar records the actual expenses and provides the corresponding receipt information.  
For our example, **₱25,000** ang approved and released amount, pero **₱22,000** ra ang actual nga nagasto. So, naa tay remaining **₱3,000** nga wala nagamit, which must be returned to the program fund.  
Importante ni nga process because ang system dili mag-assume nga once released ang money, nagasto na dayon ang entire amount. Kinahanglan gihapon i-submit ang actual expenses and receipts para ma-verify sa Finance Officer.

---

### STEP 9 – FINANCE OFFICER: LIQUIDATION VERIFICATION AND RECONCILIATION (`8:45–9:50`)

**ACTION:**
- Log in as **`finance.ldf`** / **`Password123!`**
- Open **`Liquidations`** → double-click **`LQ-2026-0001`**
  - Remarks: **`Receipts verified and ₱3,000 returned.`** → click **`Verify Liquidation`**
- Open **`Transaction Ledger`** → show KPIs & green **`Financial Reconciliation Verified (Variance ₱0.00)`** banner
- Open **`Reports`** → show 4 reports & **`Export Full Board Pack (PDF)`** → **`Log Out`**

**SAY:**  
Now, the Finance Officer independently reviews the submitted liquidation.  
After checking the receipts and confirming nga na-return na ang **₱3,000**, Finance verifies the liquidation, and the system credits the returned amount back into the program's financial records.  
Now, let's open our **Transaction Ledger**.  
Initially, the organization received **₱50,000**. Out of that amount, **₱25,000** was released for the expense, and **₱3,000** was returned because dili man nagamit ang entire amount.  
So, our remaining funds are: **₱50,000 minus ₱25,000 plus ₱3,000 = ₱28,000**—consisting of **₱18,000** remaining in the program fund and **₱10,000** in the unallocated general fund.  
As we can see, our reconciliation variance is **₱0.00**, and open unliquidated requests is **0**. Walay discrepancy sa atong financial records.  
The system also prevents program closure kung naa pay unresolved requests, remaining program funds, or disbursements nga wala pa ma-verify ang liquidation.

---

## PART 3 – PLATFORM SECURITY AND TECHNICAL FEATURES
### STEP 10 – SUPER ADMIN: AUDIT LOGS, CLOUD SYNC, AND BACKUP (`9:50–13:30`)

#### ACTION 1 – AUDIT LOGS
- Log in as **`superadmin`** / **`Password123!`**
- Open **`Audit Logs`** → click **`Verify Integrity`** → show green **`Audit Chain Verified`** banner

**SAY:**  
So, nahuman na nato ang complete financial workflow. Before we end, I will also show the technical features nga among gi-implement to protect the system and its records.  
First, we have the **Audit Log** module. Every important activity inside the system is recorded together with the user and transaction details.  
We implemented an integrity verification feature using a **SHA-256-based hash chain** to detect possible unauthorized changes, and within the application, audit records are strictly protected from editing and deletion.

#### ACTION 2 – CLOUD SYNCHRONIZATION
- Open **`Sync`** → click **`Sync Now`** → click **`Verify Deep Cloud Parity`**
- Show **`100% Deep Cloud Parity Verified (Zero Drift)`** across all **13 matched areas** (0 missing, 0 extra, 0 orphaned)

**SAY:**  
Next, we have our **Local and Cloud Synchronization**.  
Since we use **SQLite** locally, even kung walay internet connection, the system still saves permitted operations locally. Once available na ang internet, the system synchronizes pending records to our **MonsterASP.NET Cloud SQL Server**.  
We implemented unique `GlobalID` identifiers, synchronization tracking, retry handling, and **idempotency**—meaning even if ma-repeat ang same sync operation, dili siya mag-create og duplicate records.  
As shown here in **Verify Deep Cloud Parity**, all **13 data areas** are matched, with zero missing, zero extra, and zero orphaned records between our local and cloud databases.

#### ACTION 3 – BACKUP AND RESTORE
- Open **`Backup`** → point out Local DB size, Cloud Connected, Auto Safety Snapshots, Pending Sync = `0`
- Click **`Create Backup File`** → save `.db`
- Click **`Verify Backup`** → select created `.db` → show green integrity, FK & SHA-256 verification
- Click **`Test Restore (Sandbox)`** → select `.db` → show green **`Isolated Test Restore Passed`**
- *(If time permits)* Click **`Restore Backup (Preview)`** → show inventory & SHA-256 → click **`Cancel`**

**SAY:**  
And lastly, we have our **Database Backup and Recovery** module.  
When I create a backup, the system saves a copy of the database and records its **SHA-256 checksum** in `BackupHistory`.  
**Verify Backup** checks SQLite integrity, foreign-key relationships, all 10 required tables, and the SHA-256 checksum to confirm valid and untampered backup files.  
**Test Restore (Sandbox)** tests the backup inside an isolated temporary database without affecting our live records, and before any real restore, the system automatically creates a safety snapshot so we can roll back if needed.

---

## PART 4 – CONCLUSION (`13:30–14:00`)

**SAY:**  
So, to summarize, **NDFMS** is more than just a system for recording donations.  
It manages the complete financial process of an NGO—from receiving donations and allocating funds, up to submitting expense requests, approving payments, releasing cash, and verifying actual expenses through liquidation.  
Aside from that, naa pud tay role-based access, organization-level data isolation, audit trails, local and cloud synchronization, and database backup and recovery.  
Our main goal is to develop a system that promotes accountability, financial accuracy, and transparency while keeping organizational records secure and accessible.  
And that concludes our demonstration of the **NGO Donation and Fund Management System**.  
Thank you, Sir and members of the panel. We are now ready for your questions.
