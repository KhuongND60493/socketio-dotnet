'use strict';

const fs = require('fs');

function createReporter() {
  const state = {
    totalSent: 0,
    totalAckReceived: 0,
    totalStatusReceived: 0,
    ackLatencies: [],
    statusLatencies: [],
    errors: { timeout: 0, unexpectedDisconnect: 0, payloadReject: 0, connectError: 0 },
    // Keyed dynamically by whatever process names MONITOR_TARGETS defines.
    peakRam: {},
    peakCpu: {},
    chaosEvents: { disconnects: 0, abnormalPayloads: 0 },
    startedAt: Date.now(),
  };

  function avg(arr) {
    if (arr.length === 0) return 0;
    return arr.reduce((a, b) => a + b, 0) / arr.length;
  }

  return {
    recordSend() {
      state.totalSent += 1;
    },
    recordAck(latencyMs) {
      state.totalAckReceived += 1;
      state.ackLatencies.push(latencyMs);
    },
    recordStatus(latencyMs) {
      state.totalStatusReceived += 1;
      if (latencyMs !== null) state.statusLatencies.push(latencyMs);
    },
    recordError(type) {
      if (state.errors[type] === undefined) state.errors[type] = 0;
      state.errors[type] += 1;
    },
    recordChaosEvent(type) {
      if (state.chaosEvents[type] === undefined) state.chaosEvents[type] = 0;
      state.chaosEvents[type] += 1;
    },
    recordSample(processName, rssKB, cpuPercent) {
      if (state.peakRam[processName] === undefined) state.peakRam[processName] = 0;
      if (state.peakCpu[processName] === undefined) state.peakCpu[processName] = 0;
      if (rssKB > state.peakRam[processName]) state.peakRam[processName] = rssKB;
      if (cpuPercent > state.peakCpu[processName]) state.peakCpu[processName] = cpuPercent;
    },

    buildSummary() {
      return {
        durationSeconds: Math.round((Date.now() - state.startedAt) / 1000),
        totalSent: state.totalSent,
        totalAckReceived: state.totalAckReceived,
        totalStatusReceived: state.totalStatusReceived,
        avgAckLatencyMs: Math.round(avg(state.ackLatencies)),
        avgStatusLatencyMs: Math.round(avg(state.statusLatencies)),
        errors: state.errors,
        chaosEvents: state.chaosEvents,
        peakRamKB: state.peakRam,
        peakCpuPercent: state.peakCpu,
      };
    },

    printSummary() {
      const summary = this.buildSummary();
      console.log('\n=== Stress test summary ===');
      console.log(JSON.stringify(summary, null, 2));
    },

    writeSummaryFile(filePath) {
      fs.writeFileSync(filePath, JSON.stringify(this.buildSummary(), null, 2));
    },
  };
}

module.exports = { createReporter };
