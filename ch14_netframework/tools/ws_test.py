# -*- coding: utf-8 -*-
"""WebSocket 端到端测试：手写协议握手 + 二进制帧，连接 skynet wsgate。
验证 ws:// 通道上 Protobuf 协议与 TCP 网关结果一致（三端统一的前提）。
不依赖第三方库，纯标准库实现。"""
import socket
import os
import base64
import struct
import sys


def varint(n):
    out = bytearray()
    while n >= 0x80:
        out.append((n & 0x7f) | 0x80)
        n >>= 7
    out.append(n)
    return bytes(out)


def field_str(num, s):
    b = s.encode()
    return varint((num << 3) | 2) + varint(len(b)) + b


def build_login_req(account, password):
    body = field_str(1, account) + field_str(2, password)
    return struct.pack('<HI', 1001, len(body)) + body


def ws_handshake(sock, host, port, path='/ws'):
    key = base64.b64encode(os.urandom(16)).decode()
    req = (f'GET {path} HTTP/1.1\r\n'
           f'Host: {host}:{port}\r\n'
           f'Upgrade: websocket\r\n'
           f'Connection: Upgrade\r\n'
           f'Sec-WebSocket-Key: {key}\r\n'
           f'Sec-WebSocket-Version: 13\r\n\r\n')
    sock.sendall(req.encode())
    resp = sock.recv(4096)
    if b'101' not in resp.split(b'\r\n')[0]:
        raise RuntimeError('握手失败: ' + resp[:200].decode(errors='replace'))
    return True


def ws_send_binary(sock, payload):
    # 客户端必须掩码；payload 长度 < 126
    mask = os.urandom(4)
    n = len(payload)
    header = bytearray([0x82])  # FIN + binary opcode
    if n < 126:
        header.append(0x80 | n)
    elif n < 65536:
        header.append(0x80 | 126)
        header.extend(struct.pack('>H', n))
    else:
        header.append(0x80 | 127)
        header.extend(struct.pack('>Q', n))
    header.extend(mask)
    masked = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
    sock.sendall(bytes(header) + masked)


def ws_recv(sock):
    def exact(n):
        data = b''
        while len(data) < n:
            chunk = sock.recv(n - len(data))
            if not chunk:
                raise EOFError()
            data += chunk
        return data

    b1, b2 = exact(2)
    opcode = b1 & 0x0f
    masked = b2 & 0x80
    n = b2 & 0x7f
    if n == 126:
        n = struct.unpack('>H', exact(2))[0]
    elif n == 127:
        n = struct.unpack('>Q', exact(8))[0]
    mask = exact(4) if masked else None
    data = exact(n)
    if mask:
        data = bytes(b ^ mask[i % 4] for i, b in enumerate(data))
    return opcode, data


def main():
    host, port = '127.0.0.1', 9001
    passed = 0
    failed = 0

    def test(name, fn):
        nonlocal passed, failed
        print(f'\n[T] {name}')
        try:
            fn()
            passed += 1
            print('   PASS')
        except Exception as e:
            failed += 1
            print(f'   FAIL: {e}')

    def t_login():
        s = socket.create_connection((host, port), 3)
        ws_handshake(s, host, port)
        ws_send_binary(s, build_login_req('ws_hero', 'pw'))
        s.settimeout(3)
        opcode, data = ws_recv(s)
        assert opcode == 2, f'期望二进制帧，实际 opcode={opcode}'
        msg_id, body_len = struct.unpack('<HI', data[:6])
        assert msg_id == 1002, f'期望 LoginResp(1002)，实际 {msg_id}'
        assert body_len > 0
        s.close()

    test('WS 登录协议双向互通（ws:// 真实握手）', t_login)

    def t_sticky():
        s = socket.create_connection((host, port), 3)
        ws_handshake(s, host, port)
        for i in range(10):
            ws_send_binary(s, build_login_req(f'u{i}', 'pw'))
        s.settimeout(3)
        count = 0
        try:
            while count < 10:
                op, data = ws_recv(s)
                if op == 2:
                    count += 1
        except socket.timeout:
            pass
        assert count == 10, f'期望 10 条响应，实际 {count}'
        s.close()

    test('WS 连续 10 条消息', t_sticky)

    print(f'\n=== WS 结果：{passed} PASS, {failed} FAIL ===')
    return 0 if failed == 0 else 1


if __name__ == '__main__':
    sys.exit(main())
