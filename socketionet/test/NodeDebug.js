import { io } from "socket.io-client";

const socket = io("http://127.0.0.1:5002", {
  path: "/socket.io",
  transports: ["polling"],
  reconnection: false,
  debug: true,
});

socket.io.on("open", () => console.log("engine open"));
socket.io.on("close", (r) => console.log("engine close:", r?.description ?? r));
socket.io.on("packet", (p) => console.log("engine packet ←", JSON.stringify(p)));

socket.on("connect", () => {
  console.log("✓ Connected:", socket.id);
  socket.emit("echo", "hello from node");
});

socket.on("echo-reply", (msg) => {
  console.log("← echo-reply:", msg);
  socket.disconnect();
  process.exit(0);
});

socket.on("connect_error", (err) => {
  console.error("✗ connect_error:", err.message, err.context ?? "");
});

setTimeout(() => {
  console.error("✗ timeout");
  process.exit(1);
}, 6000);
