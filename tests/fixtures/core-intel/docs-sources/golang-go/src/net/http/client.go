// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
package http

// A Client is an HTTP client. Its zero value ([DefaultClient]) is a
// usable client that uses [DefaultTransport].
type Client struct {
	Timeout int
}

// Do sends an HTTP request and returns an HTTP response, following
// policy (such as redirects, cookies, auth) as configured on the client.
func (c *Client) Do(req *Request) (*Response, error) {
	return nil, nil
}

// Get issues a GET to the specified URL.
func Get(url string) (resp *Response, err error) {
	return nil, nil
}

// HTTP status codes as registered with IANA.
const (
	StatusContinue = 100 // RFC 9110, 15.2.1
	// StatusOK is the code of a successful request.
	StatusOK = 200
	statusPrivate = 1
)

// DefaultClient is the default Client and is used by Get.
var DefaultClient = &Client{}
