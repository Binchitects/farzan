# Suspicious Certutil Download (Sigma rules, log analysis and detection)

Detects certutil used to download a file with -urlcache, a living-off-the-land download.

- Status: test
- Level: high
- Author: Fixture Author
- Date: 2020-01-01
- Log source: category=process_creation, product=windows
- Tags: attack.command-and-control, attack.t1105
- Falsepositives: Administrators
- References: https://attack.mitre.org/techniques/T1105/

## The rule

```yaml
title: Suspicious Certutil Download
id: 19b08b1c-861d-4e75-a1ef-ea0c1baf202b
status: test
description: Detects certutil used to download a file with -urlcache, a living-off-the-land download.
references:
    - https://attack.mitre.org/techniques/T1105/
author: Fixture Author
date: 2020-01-01
tags:
    - attack.command-and-control
    - attack.t1105
logsource:
    category: process_creation
    product: windows
detection:
    selection:
        Image|endswith: '\certutil.exe'
        CommandLine|contains: '-urlcache'
    condition: selection
falsepositives:
    - Administrators
level: high
```

---

Source: Sigma rules, https://github.com/SigmaHQ/sigma/blob/master/rules/windows/process_creation/proc_creation_win_susp_certutil_download.yml (Detection Rule License 1.1, rule by Fixture Author).
