import { io as Client } from "socket.io-client";
import { strict as assert } from "assert";

const BASE_URL = "http://127.0.0.1:5002";

async function delay(ms) {
  return new Promise(resolve => setTimeout(resolve, ms));
}

function waitFor(socket, event) {
  return new Promise((resolve) => {
    socket.once(event, resolve);
  });
}

async function runTests() {
  console.log("\n=== Socket.IO v4.8.4 Client Test Suite ===\n");
  let passed = 0, failed = 0;

  // Test 1: Basic connection
  console.log("Test 1: Basic connection...");
  try {
    const client = new Client(BASE_URL, {
      reconnection: false,
      transports: ["websocket", "polling"],
    });
    
    await waitFor(client, "connect");
    console.log(`✓ Connected with id: ${client.id}`);
    assert(client.connected, "Should be connected");
    passed++;
    
    client.disconnect();
    await delay(100);
  } catch (e) {
    console.error(`✗ Failed: ${e.message}`);
    failed++;
  }

  // Test 2: Echo event (server receives and sends back)
  console.log("\nTest 2: Echo event...");
  try {
    const client = new Client(BASE_URL, {
      reconnection: false,
      transports: ["websocket", "polling"],
    });
    
    await waitFor(client, "connect");
    
    client.emit("echo", "hello-from-node");
    const reply = await waitFor(client, "echo-reply");
    
    assert.equal(reply, "hello-from-node", "Echo should match sent message");
    console.log(`✓ Echo-reply received: ${reply}`);
    passed++;
    
    client.disconnect();
    await delay(100);
  } catch (e) {
    console.error(`✗ Failed: ${e.message}`);
    failed++;
  }

  // Test 3: Multiple clients
  console.log("\nTest 3: Multiple concurrent clients...");
  try {
    const clients = [];
    for (let i = 0; i < 5; i++) {
      const client = new Client(BASE_URL, {
        reconnection: false,
        transports: ["websocket", "polling"],
      });
      clients.push(client);
    }
    
    await Promise.all(clients.map(c => waitFor(c, "connect")));
    console.log(`✓ All 5 clients connected`);
    
    for (let client of clients) {
      client.disconnect();
    }
    await delay(100);
    passed++;
  } catch (e) {
    console.error(`✗ Failed: ${e.message}`);
    failed++;
  }

  // Test 4: Polling transport
  console.log("\nTest 4: Polling transport...");
  try {
    const client = new Client(BASE_URL, {
      reconnection: false,
      transports: ["polling"],
    });
    
    await waitFor(client, "connect");
    console.log(`✓ Connected via polling, id: ${client.id}`);
    
    client.emit("echo", "polling-test");
    const reply = await waitFor(client, "echo-reply");
    assert.equal(reply, "polling-test", "Polling echo should work");
    console.log(`✓ Polling echo-reply: ${reply}`);
    passed++;
    
    client.disconnect();
    await delay(100);
  } catch (e) {
    console.error(`✗ Failed: ${e.message}`);
    failed++;
  }

  // Test 5: Rapid fire events
  console.log("\nTest 5: Rapid fire events...");
  try {
    const client = new Client(BASE_URL, {
      reconnection: false,
      transports: ["websocket", "polling"],
    });
    
    await waitFor(client, "connect");
    
    const promises = [];
    for (let i = 0; i < 10; i++) {
      client.emit("echo", `msg-${i}`);
      promises.push(
        new Promise((resolve) => {
          client.once("echo-reply", resolve);
        })
      );
    }
    
    const replies = await Promise.all(promises);
    assert.equal(replies.length, 10, "Should receive all 10 replies");
    console.log(`✓ Received all 10 rapid-fire echo replies`);
    passed++;
    
    client.disconnect();
    await delay(100);
  } catch (e) {
    console.error(`✗ Failed: ${e.message}`);
    failed++;
  }

  // Summary
  console.log(`\n=== Test Results ===`);
  console.log(`Passed: ${passed}`);
  console.log(`Failed: ${failed}`);
  console.log(`Total:  ${passed + failed}\n`);
  
  if (failed > 0) {
    process.exit(1);
  }
}

runTests().catch(e => {
  console.error("Test suite error:", e);
  process.exit(1);
});
