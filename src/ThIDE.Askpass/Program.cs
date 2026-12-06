// thide-askpass "<prompt>": asks the running ThIDE (see AskpassClient) and prints the answer.
// Exit 0 with the answer on stdout; 1 when the user cancelled or the request was refused; 2 when it
// was not started by ThIDE's git.

using Therion.Vcs;

return AskpassClient.Run(args, Environment.GetEnvironmentVariable, Console.OpenStandardOutput(), Console.Error);
