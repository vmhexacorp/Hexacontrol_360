# How the Entra, Defender and Intune percentages are calculated

Source: `backend/src/HexaControl.Connectors/Graph/GraphPostureSource.cs` (live mode, `Connectors:Mode=Live`).

All three tiles are simple ratios from **read-only Microsoft Graph** calls. Results are cached for `Graph:CacheSeconds` (default 300 s), so they can lag the portals by up to 5 minutes. In Mock mode the tiles show seed data instead.

## Entra: MFA registration rate

| Item | Detail |
|---|---|
| Source | `GET /v1.0/reports/authenticationMethods/userRegistrationDetails` (one row per user) |
| Formula | `round(100 × users with isMfaRegistered = true ÷ all users returned)` |
| Portal check | Entra → Protection → Authentication methods → Activity → Registration |

**Caveats**
- The denominator includes guests, disabled accounts and service or shared mailboxes. These usually have no MFA, so the number is lower than the real human-user rate.
- "Registered" does not mean "enforced". Conditional Access or Security Defaults can still leave MFA unenforced.
- The tile is labelled "Entra" but it is only the MFA score. Conditional Access, role assignments and guest activity only add to the improvement count and fact lines.
- Priority item "N privileged accounts without MFA" = rows where `isAdmin = true` and `isMfaRegistered = false`.

## Intune: device compliance rate

| Item | Detail |
|---|---|
| Source | `GET /v1.0/deviceManagement/managedDevices` |
| Formula | `round(100 × devices with complianceState = "compliant" ÷ all managed devices)` |
| Portal check | Intune → Devices → Monitor → Device compliance |

**Caveats**
- Devices in `inGracePeriod`, `unknown`, `configManager` or `error` count as not compliant in the percentage. Only `noncompliant` is counted in "N non-compliant", so `100 − pct` can be larger than that count.
- Stale devices (no sync in 30 days) keep their last state and still count.

## Defender: Microsoft Secure Score

| Item | Detail |
|---|---|
| Source | `GET /v1.0/security/secureScores?$top=1` (latest snapshot) |
| Formula | `round(100 × currentScore ÷ maxScore)` |
| Portal check | Defender portal → Secure score |

**Caveats**
- Secure Score covers the whole Microsoft 365 tenant (identity, devices, apps, data). It is **not** a Defender-only measure, so the "Defender" label overstates it.
- Open incidents, endpoint onboarding coverage and ASR events appear only as fact lines. They do not affect the percentage.
- If the secure score call fails (needs `SecurityEvents.Read.All`), the tile shows no percentage.

## "N improvements"

A heuristic count of failed checks per workload. Examples for Entra: any privileged account without MFA, MFA below 100%, any inactive guests (over 90 days), any directory role assignments. Some checks are nearly always true, so the count does not measure the number of real findings.

## Are the numbers correct?

The arithmetic is correct. The risk is in what the labels imply. To verify, compare against the portals listed above, or run the same Graph calls in Graph Explorer and count the results.

## Suggested improvements (not yet implemented)

1. Rename the tiles to say what they measure: "Entra · MFA registered", "Intune · Compliant", "Defender · Secure Score (tenant)".
2. Exclude guests and disabled accounts from the Entra denominator, or show both figures.
3. Show a "Not compliant / unknown" breakdown for Intune.
