"""Loopback-only UDP relay for two Windows regression clients."""
import argparse
import csv
import heapq
import random
import selectors
import socket
import time


def delivery_types(payload):
    """Read Tugboat's bundled LiteNetLib headers, keeping game payloads out of the trace."""
    if not payload:
        return []
    kind = payload[0] & 0x1F
    if kind == 12:  # Merged: one header byte, then little-endian length and data per packet.
        kinds = []
        offset = 1
        while offset + 2 <= len(payload):
            size = int.from_bytes(payload[offset:offset + 2], "little")
            offset += 2
            if not size or offset + size > len(payload):
                break
            packet = payload[offset:offset + size]
            if (packet[0] & 0x1F) != 12:
                kinds.extend(delivery_types(packet))
            offset += size
        return kinds
    if kind == 0:
        return ["unreliable"]
    if kind == 1 and len(payload) >= 4 and payload[3] % 4 == 2:
        sequence = int.from_bytes(payload[1:3], "little")
        return [f"reliable_ordered:{payload[3] // 4}:{sequence}"]
    return [{2: "ack", 5: "connect_request", 6: "connect_accept", 7: "disconnect"}.get(kind, f"control_{kind}")]


def relay(server_port, client_ports, delay, jitter, loss, seed, trace):
    rng = random.Random(seed)
    selector = selectors.DefaultSelector()
    links = []
    for port in client_ports:
        downstream = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        downstream.bind(("127.0.0.1", port))
        upstream = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        upstream.bind(("127.0.0.1", 0))
        upstream.connect(("127.0.0.1", server_port))
        index = len(links)
        links.append([downstream, upstream, None])
        selector.register(downstream, selectors.EVENT_READ, (index, False))
        selector.register(upstream, selectors.EVENT_READ, (index, True))

    print(f"relay ready delayMs={delay} jitterMs={jitter} loss={loss} seed={seed} ports={client_ports}", flush=True)
    writer = csv.writer(trace) if trace else None
    if writer:
        writer.writerow(("elapsed_ms", "link", "direction", "transport", "source_port", "destination_port",
                         "bytes", "delivery", "decision", "delay_ms"))
    started = time.monotonic()
    queue = []
    forwarded = dropped = serial = 0
    while True:
        now = time.monotonic()
        while queue and queue[0][0] <= now:
            _, _, target, payload, address = heapq.heappop(queue)
            if address is None:
                target.send(payload)
            else:
                target.sendto(payload, address)
            forwarded += 1
            if forwarded % 200 == 0:
                print(f"relay forwarded={forwarded} dropped={dropped}", flush=True)
        timeout = max(0, queue[0][0] - time.monotonic()) if queue else None
        for event, _ in selector.select(timeout):
            index, from_server = event.data
            link = links[index]
            try:
                payload, address = event.fileobj.recvfrom(65535)
            except ConnectionResetError:
                continue
            if not from_server:
                if link[2] is None:
                    link[2] = address
                if address != link[2]:
                    continue
            elif link[2] is None:
                continue
            drop = rng.random() < loss
            delay_ms = 0 if drop else max(0, delay + rng.uniform(-jitter, jitter))
            if writer:
                writer.writerow((round((time.monotonic() - started) * 1000, 3), index + 1,
                                 "server_to_client" if from_server else "client_to_server", "UDP",
                                 address[1], event.fileobj.getsockname()[1], len(payload),
                                 "|".join(delivery_types(payload)), "drop" if drop else "forward", round(delay_ms, 3)))
            if drop:
                dropped += 1
                if dropped == 1:
                    print("relay dropped=1", flush=True)
                continue
            serial += 1
            send_at = time.monotonic() + delay_ms / 1000
            destination = (link[0], link[2]) if from_server else (link[1], None)
            heapq.heappush(queue, (send_at, serial, destination[0], payload, destination[1]))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("server", type=int)
    parser.add_argument("clients", type=int, nargs=2)
    parser.add_argument("--delay", type=float, default=8)
    parser.add_argument("--jitter", type=float, default=4)
    parser.add_argument("--loss", type=float, default=0.02)
    parser.add_argument("--seed", type=int, default=43817)
    parser.add_argument("--trace")
    args = parser.parse_args()
    if args.delay < 0 or args.jitter < 0 or not 0 <= args.loss < 1:
        parser.error("delay and jitter must be nonnegative, and loss must be in [0, 1)")
    if args.trace:
        with open(args.trace, "w", encoding="utf-8", newline="", buffering=1) as trace:
            relay(args.server, args.clients, args.delay, args.jitter, args.loss, args.seed, trace)
    else:
        relay(args.server, args.clients, args.delay, args.jitter, args.loss, args.seed, None)
