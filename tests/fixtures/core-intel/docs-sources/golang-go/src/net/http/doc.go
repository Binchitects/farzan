// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
// Copyright 2011 The Go Authors. All rights reserved.

// Package http provides HTTP client and server implementations.
//
// Get, Head, Post, and PostForm make HTTP (or HTTPS) requests:
//
//	resp, err := http.Get("http://example.com/")
//
// The client must close the response body when finished:
//
//   - when the body is read to the end
//   - when it is closed
package http
