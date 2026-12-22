# Specialist review pack: Policy Advisor content

**For:** a Microsoft security specialist (Entra, Intune, Defender, Purview).
**Purpose:** confirm, correct or reject the text below so it can stop being marked "draft pending SME".
**Generated from:** `backend/data/seed/catalogue.json`, `SignIns.cs` and `Licences.cs` (catalogue version 0.1.0-mvp). Edit those files, not this pack.

## How to review
For every item mark **OK**, **Change** (write the corrected text) or **Remove**. Anything you cannot verify, mark **Unsure**; it will stay a draft.
The tool is recommendation-only: nothing here is applied to a tenant. Wrong wording is still harmful, because an administrator may act on it.

**Gap:** several plans have the placeholder test step "Pending SME validation" instead of real test steps. Please write them; they are the most useful thing a reviewer can add.

## Questions that matter most
1. Are the **prerequisites** complete and correct for each plan (licences, agents, settings)?
2. Are any **recommendations unsafe as written**? For example lockout risk, missing exclusions, break-glass accounts, or order of rollout.
3. Do the **rollout stages** (Audit, Validate false positives, Warn, Approved blocking) make sense for each product, or does the product use different stages?
4. Are the **product names and portal menu paths** current?
5. Is anything **stated as fact that depends on tenant configuration**?


## PA-02: Secure admins

**Question users ask:** Secure privileged administrators using phishing-resistant authentication  
**Objective shown:** Secure privileged administrators using phishing-resistant authentication  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| ENT-AUTH-01: Phishing-resistant authentication strength for directory roles, PIM-eligible assignments | Entra | Authentication-strength Conditional Access requiring phishing-resistant MFA for directory roles. Register FIDO2 / Windows Hello / certificate methods for the 4 privileged accounts with gaps. Convert the 11 permanent role assignments to PIM-eligible. Exclude monitored break-glass accounts. | Entra ID P2 for PIM | OK / Change / Remove / Unsure |
| INT-CMP-01: Compliant-device requirement for admin portals | Intune | Require a compliant device for admin portals. | none | OK / Change / Remove / Unsure |
| DEF-ID-01: Identity and sign-in alerts on privileged activation | Defender | Identity and sign-in alerts on privileged activation. | none | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- 11 permanent privileged-role assignments vs PIM-required activation  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-03: Reduce sharing

**Question users ask:** Reduce external sharing without blocking approved partners  
**Objective shown:** Reduce external sharing without blocking approved partners  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| ENT-XT-01: Partner allow-list, cross-tenant access settings, guest access review | Entra | Partner domain allow-list and cross-tenant access settings for approved partners. Access review for the 31 inactive guests. | none | OK / Change / Remove / Unsure |
| PUR-LBL-01: Confidential label restricting external sharing; DLP for external sharing | Purview | Confidential label restricting external sharing. DLP for sensitive content shared externally (86 flagged events as baseline). | none | OK / Change / Remove / Unsure |
| ENT-CA-02: Session controls for unmanaged devices | SharePoint / Conditional Access | Session controls for unmanaged devices. | none | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Browser access allowed while download is unrestricted on unmanaged SharePoint  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-04: Block legacy auth

**Question users ask:** Block legacy authentication and require MFA for all users  
**Objective shown:** Block legacy authentication and require MFA for all users  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| ENT-LEG-01: Block legacy authentication with Conditional Access | Entra | Conditional Access policy blocking legacy authentication client types, started in report-only. Review sign-in logs for legacy protocol use first, and exclude only documented service accounts that have an owner and an expiry date. | Review sign-in logs for legacy authentication usage; Entra ID P1 for Conditional Access | OK / Change / Remove / Unsure |
| ENT-MFA-01: Require MFA for all users | Entra | Require MFA for all users through Conditional Access, with monitored break-glass exclusions. | Confirm MFA registration coverage before enforcement | OK / Change / Remove / Unsure |
| DEF-SIGNIN-01: Alerts for legacy-protocol sign-ins and password spray | Defender | Alert on sign-ins that use legacy protocols and on password-spray patterns while the policy is in report-only. | none | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Service accounts and older mail clients that still depend on legacy authentication  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-05: Compliant devices

**Question users ask:** Require compliant devices for access to Microsoft 365  
**Objective shown:** Require compliant devices for access to Microsoft 365  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| INT-CMP-02: Device compliance policy baseline | Intune | Define device compliance policies (supported OS version, disk encryption, firewall, Defender for Endpoint risk level) and assign them to the in-scope device groups. | Intune enrolment of in-scope devices; Agree compliance grace period and user notifications | OK / Change / Remove / Unsure |
| ENT-CA-03: Require compliant device for Microsoft 365 apps | Entra | Conditional Access grant control requiring a compliant device for Microsoft 365 apps. Start in report-only and keep a documented browser-only path for unmanaged devices. | Entra ID P1 for Conditional Access; Check Conditional Access exclusions and report-only | OK / Change / Remove / Unsure |
| DEF-DEV-01: Defender for Endpoint risk score in device compliance | Defender | Connect Defender for Endpoint so the machine risk score feeds the Intune compliance state. | Defender for Endpoint onboarded on in-scope devices | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Unmanaged and personal devices lose access unless a browser-only path is kept  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-06: Label sensitive data

**Question users ask:** Automatically label and protect sensitive documents  
**Objective shown:** Automatically label and protect sensitive documents  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| PUR-LBL-02: Sensitivity label taxonomy with auto-labelling | Purview | Publish an approved label taxonomy and enable auto-labelling for content that matches sensitive information types, starting in simulation mode. | Purview Information Protection licence for auto-labelling; Label taxonomy approved by the data owner | OK / Change / Remove / Unsure |
| PUR-DLP-02: Label-based DLP for sensitive content | Purview | DLP policies that use the sensitivity labels to warn on, or restrict, sharing and copying to unsanctioned destinations. Start in audit. | Purview DLP licence | OK / Change / Remove / Unsure |
| ENT-CA-02: Session controls for unmanaged devices | SharePoint / Conditional Access | Label-based session controls (browser-only, no download) for labelled content opened from unmanaged devices. | Entra ID P1 for Conditional Access session controls | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Auto-applied encryption can block clients that cannot open protected files  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-07: Protect mobile devices

**Question users ask:** Protect company data on personal and mobile devices  
**Objective shown:** Protect company data on personal and mobile devices  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| INT-MAM-01: App protection policies for corporate data on personal and managed mobile devices | Intune | App protection policies that encrypt corporate data in approved apps, require a PIN and restrict copy and paste to unmanaged apps, without enrolling personal devices. | Approved mobile apps identified; Intune licences assigned | OK / Change / Remove / Unsure |
| ENT-CA-04: Conditional Access: require approved client app or app protection policy for mobile access | Entra + Intune | Conditional Access requiring an approved client app or an app protection policy for mobile access to Microsoft 365. Start in report-only. | Check Conditional Access exclusions and report-only | OK / Change / Remove / Unsure |
| INT-CMP-02: Device compliance policy baseline | Intune | Compliance policy for enrolled corporate devices (operating system version, encryption, device lock) so Conditional Access can rely on device state. | none | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Users on unsupported mobile apps could lose access once enforced  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-08: Stop phishing email

**Question users ask:** Protect users from phishing and malicious email  
**Objective shown:** Protect users from phishing and malicious email  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| DEF-MDO-01: Anti-phishing, Safe Links and Safe Attachments via preset security policies | Defender for Office 365 | Apply the preset security policies for Defender for Office 365 (anti-phishing, Safe Links, Safe Attachments), starting with the Standard level for a pilot group. | Defender for Office 365 licences assigned; Mail flow and any third-party email filters understood | OK / Change / Remove / Unsure |
| DEF-MDO-02: User reporting of suspicious messages and automated investigation review | Defender for Office 365 | Let users report suspicious messages and review automated investigation results. | none | OK / Change / Remove / Unsure |
| ENT-MFA-01: Require MFA for all users | Entra | Require multifactor authentication so a phished password alone cannot sign in. | none | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Third-party email filtering in front of Microsoft 365 can reduce protection accuracy  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-09: Review guest access

**Question users ask:** Review and clean up guest and inactive account access  
**Objective shown:** Review and clean up guest and inactive account access  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| ENT-GOV-01: Recurring access reviews for guests and group or application memberships | Entra | Recurring access reviews for guest users and for group and application memberships, with reviewers who own the data. | Entra ID Governance or P2 licensing for access reviews | OK / Change / Remove / Unsure |
| ENT-XT-01: Partner allow-list, cross-tenant access settings, guest access review | Entra | Limit who can invite guests and which partner domains are allowed. | none | OK / Change / Remove / Unsure |
| ENT-GOV-02: Disable and remove inactive or denied guest and stale accounts | Entra | Disable, then remove, guests and accounts that stay inactive or are denied in review, with a recovery window. | Business owners agree the inactivity threshold | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Removing guest access can break active partner projects  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-10: Emergency access accounts

**Question users ask:** Protect emergency access (break-glass) accounts  
**Objective shown:** Protect emergency access (break-glass) accounts  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| ENT-BG-01: Emergency access (break-glass) accounts excluded from Conditional Access and monitored | Entra | Keep a small number of cloud-only emergency access accounts, excluded from Conditional Access policies, with strong credentials stored securely. | none | OK / Change / Remove / Unsure |
| DEF-SIGNIN-01: Alerts for legacy-protocol sign-ins and password spray | Defender | Alert on every sign-in by an emergency access account. | none | OK / Change / Remove / Unsure |
| ENT-BG-02: Regular test and review of emergency access sign-in and exclusions | Entra | Test emergency sign-in on a regular schedule and review the exclusions. | Named owners for emergency access accounts | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Excluding accounts from Conditional Access removes MFA protection, so monitoring is essential  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- Pending SME validation  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## PA-11: Block a website

**Question users ask:** Block access to a website or domain on company devices  
**Objective shown:** Block access to {target} on company devices  
**Review status in the product:** draft-pending-SME

| Control | Product | What we tell the administrator | Prerequisites we list | Review |
|---|---|---|---|---|
| DEF-NET-01: Custom network indicator for a website or domain (audit, warn or block) | Defender | Create a custom network indicator for the domain {target} in Microsoft Defender, starting with the Audit action. The indicator applies to the domain and its subdomains. Move to Warn, then Block, only after the audit results are reviewed. | Defender for Endpoint Plan 1 or Plan 2 licence | OK / Change / Remove / Unsure |
| DEF-NET-02: Network protection in block mode and SmartScreen so the indicator is enforced in the browsers in use | Defender | Turn on network protection in block mode so the indicator also applies in browsers other than Microsoft Edge. Keep SmartScreen on for Edge. | Microsoft Defender Antivirus in active mode on the devices | OK / Change / Remove / Unsure |
| DEF-NET-03: Devices onboarded to Defender for Endpoint with Custom network indicators turned on | Defender | Confirm the devices in scope are onboarded to Defender for Endpoint and that Custom network indicators is turned on in the Defender advanced features. | Devices in scope onboarded to Defender for Endpoint | OK / Change / Remove / Unsure |

**Conflicts and limits we state**

- Outside Microsoft Edge, only the whole domain can be blocked. A single page (a full URL path over HTTPS) cannot be blocked in other browsers.  `[ OK / Change / Remove / Unsure ]`
- Changes can take a while to reach devices, so test results may lag.  `[ OK / Change / Remove / Unsure ]`
- Devices that are not onboarded or not managed are not covered.  `[ OK / Change / Remove / Unsure ]`

**Test steps we give**

- On an onboarded test device, open {target} in Edge and in a second browser. In audit mode both should load and the visit should be recorded.  `[ OK / Change / Remove / Unsure ]`
- After moving to warn or block, confirm the warning or block page appears and the event is visible in Defender.  `[ OK / Change / Remove / Unsure ]`
- Confirm an unrelated website still opens normally.  `[ OK / Change / Remove / Unsure ]`

**Reviewer notes:**


## Rollout stages (shared by all plans)

**Audit → Warn → Block**

- Audit: Report-only; collect matches without user impact.
- Validate false positives: Review matches with the policy owner.
- Warn: User notification while tuning false positives.
- Approved blocking: Only after administrator approval.

**Audit only**

- Audit: Report-only; collect matches without user impact.
- Validate false positives: Review matches with the policy owner.

**Block with override**

- Audit: Report-only; collect matches without user impact.
- Validate false positives: Review matches with the policy owner.
- Block with override: Only after administrator approval.

## PA-11 (Block a website): specific points to verify

These are statements the author wrote from general knowledge and could not verify against a tenant.
- Custom network indicators for URLs/domains apply to the domain **and its subdomains**.
- Actions available on an indicator are **Allow, Audit, Warn, Block**, and we map the product's modes onto them.
- **Network protection in block mode** is needed for the indicator to apply in browsers other than Microsoft Edge; Edge uses SmartScreen.
- A full URL path over HTTPS is only enforced in Edge; other browsers get **domain-level** blocking.
- The **Custom network indicators** switch lives under Settings > Endpoints > General > Advanced features.
- Licence: Defender for Endpoint Plan 1 or Plan 2 (or an E5 / Business Premium bundle) is sufficient.
- Antivirus must be in **active mode** (not passive) for network protection.
- Propagation to devices can take a while (we give no number on purpose; should we?).
- Portal paths used in the checks table: Microsoft 365 admin center > Billing > Licenses; Defender portal > Assets > Devices; Intune admin center > Endpoint security > Attack surface reduction; Intune > Devices > Configuration; Defender portal > Settings > Endpoints > Rules > Indicators > URLs/Domains.
- Protected domains we refuse to draft a block for: microsoftonline.com, microsoft.com, office.com, office365.com, microsoft365.com, live.com, outlook.com, windows.net, windows.com, azure.com, azureedge.net, sharepoint.com, onmicrosoft.com, msauth.net, msftauth.net, msauthimages.net. Is the list sensible? What is missing?

## Sign-in error explanations (shown to administrators)

| Code | Title | What it means (our words) | Suggested next check | Review |
|---|---|---|---|---|
| 50053 | The account is locked | Microsoft locked the account after too many failed sign-in attempts. | Check in Entra whether the account is locked and wait for the lockout to end, or ask the user to reset the password. | OK / Change / Remove / Unsure |
| 50057 | The account is disabled | The user account is turned off. | Check whether the account is enabled in Entra, and why it was disabled. | OK / Change / Remove / Unsure |
| 50055 | The password has expired | The user must set a new password. | Ask the user to reset the password. | OK / Change / Remove / Unsure |
| 50126 | Wrong username or password | The user typed a username or password that Microsoft did not accept. | Ask the user to retry or reset the password. Several in a row can lock the account. | OK / Change / Remove / Unsure |
| 50034 | The account was not found | No account matches the name that was typed. | Check the sign-in name the user typed and which directory it belongs to. | OK / Change / Remove / Unsure |
| 50074 | A second step (MFA) is required | The sign-in needs multi-factor authentication and it was not completed. | Check that the user can reach their authenticator method and has registered one. | OK / Change / Remove / Unsure |
| 50076 | A second step (MFA) is required by policy | A policy requires multi-factor authentication for this sign-in. | Check that the user has registered an MFA method and can use it from this place. | OK / Change / Remove / Unsure |
| 50079 | The user must register for MFA | The user has no second sign-in method registered yet. | Ask the user to register an MFA method, or check the registration campaign. | OK / Change / Remove / Unsure |
| 50097 | The device must be identified | The sign-in needs a known device and the device did not identify itself. | Check that the device is registered or joined to Entra. | OK / Change / Remove / Unsure |
| 50158 | An extra security check was not passed | An external security check required by a policy was not completed. | Check which policy asks for the extra check. | OK / Change / Remove / Unsure |
| 53000 | The device does not meet the required state | A Conditional Access policy needs a compliant device and this device is not compliant. | Check whether the device is marked compliant in Intune, and which compliance rule it fails. | OK / Change / Remove / Unsure |
| 53001 | The device is not joined to the domain | A Conditional Access policy needs a domain-joined or hybrid-joined device. | Check how the device is joined in Entra. | OK / Change / Remove / Unsure |
| 53003 | Blocked by a Conditional Access policy | A Conditional Access policy blocked this sign-in. | Open the policy named in this record and check its conditions and exclusions. | OK / Change / Remove / Unsure |
| 65001 | The app needs consent | The user or an administrator has not yet agreed to what this app may access. | Check the app's permission consent in Entra. | OK / Change / Remove / Unsure |

Also confirm: does `GET /v1.0/auditLogs/signIns` return only **interactive** sign-ins (we state this as a limit)?

## Licence names we display

| Part number | Name we show | Review |
|---|---|---|
| SPE_E3 | Microsoft 365 E3 | OK / Change |
| SPE_E5 | Microsoft 365 E5 | OK / Change |
| SPE_F1 | Microsoft 365 F3 | OK / Change |
| ENTERPRISEPACK | Office 365 E3 | OK / Change |
| ENTERPRISEPREMIUM | Office 365 E5 | OK / Change |
| SPB | Microsoft 365 Business Premium | OK / Change |
| O365_BUSINESS_PREMIUM | Microsoft 365 Business Standard | OK / Change |
| O365_BUSINESS_ESSENTIALS | Microsoft 365 Business Basic | OK / Change |
| EMS | Enterprise Mobility + Security E3 | OK / Change |
| EMSPREMIUM | Enterprise Mobility + Security E5 | OK / Change |
| AAD_PREMIUM | Entra ID P1 | OK / Change |
| AAD_PREMIUM_P2 | Entra ID P2 | OK / Change |

Note for review: `SPE_F1` is shown as "Microsoft 365 F3". Please confirm the mapping, and add any part numbers you see in real tenants.

## Sign-off

Reviewer name and role: ____________  Date: ________  Scope reviewed: all / PA-__ to PA-__

When a plan is approved, remove its `status` line in `catalogue.json`, set `readinessScore` if a score is agreed, and replace "Pending SME validation" test steps.
