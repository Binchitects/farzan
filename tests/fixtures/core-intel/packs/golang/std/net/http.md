# Package net/http

import "net/http"

Package http provides HTTP client and server implementations.

Get, Head, Post, and PostForm make HTTP (or HTTPS) requests:

```go
resp, err := http.Get("http://example.com/")
```

The client must close the response body when finished:

- when the body is read to the end
- when it is closed

## Client

`type Client struct`

A Client is an HTTP client. Its zero value ([DefaultClient]) is a
usable client that uses [DefaultTransport].

## Client.Do

`func (c *Client) Do(req *Request) (*Response, error)`

Do sends an HTTP request and returns an HTTP response, following
policy (such as redirects, cookies, auth) as configured on the client.

## Get

`func Get(url string) (resp *Response, err error)`

Get issues a GET to the specified URL.

## StatusContinue

`const StatusContinue = 100`

RFC 9110, 15.2.1

HTTP status codes as registered with IANA.

## StatusOK

`const StatusOK = 200`

StatusOK is the code of a successful request.

HTTP status codes as registered with IANA.

## DefaultClient

`var DefaultClient = &Client{}`

DefaultClient is the default Client and is used by Get.
