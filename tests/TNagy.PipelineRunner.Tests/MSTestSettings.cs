// The tests start real processes (bash, and a fake docker client). Running them in parallel
// intermittently crashed the test host with "Internal CLR error" (about 3 of 10 runs on main);
// serial runs were stable (0 of 10). The suite takes under a second, so it runs serially.
[assembly: DoNotParallelize]
