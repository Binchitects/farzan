# Zeek conn.log fields (Zeek 8.0.0, log analysis and detection)

Zeek writes `conn.log` (one line per record). Fields marked optional are `-` when unset. A field of type `conn_id` is written as four columns: `id.orig_h`, `id.orig_p`, `id.resp_h`, `id.resp_p` (originator and responder address and port).

### ts

Type: time

This is the time of the first packet.

### uid

Type: string

A unique identifier of the connection.

### duration

Type: interval (optional)

The amount of time the connection lasted.

---

Source: Zeek 8.0.0, https://github.com/zeek/zeek/blob/master/scripts/base/protocols/conn/main.zeek (BSD-3-Clause, © the Regents of the University of California, LBNL and ICSI).
