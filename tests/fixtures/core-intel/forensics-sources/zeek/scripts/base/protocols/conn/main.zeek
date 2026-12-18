module Conn;

export {
	redef enum Log::ID += { LOG };

	type Info: record {
		## This is the time of the first packet.
		ts:           time            &log;
		## A unique identifier of the connection.
		uid:          string          &log;
		## The amount of time the connection lasted.
		duration:     interval        &log &optional;
	};
};

event zeek_init() &priority=5
	{
	Log::create_stream(Conn::LOG, [$columns=Info, $path="conn"]);
	}
